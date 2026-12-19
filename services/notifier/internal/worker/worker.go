// Package worker runs the claim → render → send → report loop.
package worker

import (
	"context"
	"log/slog"
	"math/rand/v2"
	"sync"
	"sync/atomic"
	"time"

	"github.com/mahitCherkui/City-Park-Maintenance-Tracker-/services/notifier/internal/metrics"
	"github.com/mahitCherkui/City-Park-Maintenance-Tracker-/services/notifier/internal/outbox"
	"github.com/mahitCherkui/City-Park-Maintenance-Tracker-/services/notifier/internal/sender"
	"github.com/mahitCherkui/City-Park-Maintenance-Tracker-/services/notifier/internal/templates"
)

// Queue is the outbox API (an interface so tests can fake it).
type Queue interface {
	Claim(ctx context.Context, max int) ([]outbox.Message, error)
	Report(ctx context.Context, id int64, r outbox.Result) error
}

// Worker delivers outbox messages.
type Worker struct {
	Queue       Queue
	Senders     sender.ByChannel
	Renderer    *templates.Renderer
	Metrics     *metrics.Registry
	Log         *slog.Logger
	BatchSize   int
	Concurrency int
	Interval    time.Duration // idle poll interval
	MaxBackoff  time.Duration // cap when the API is unreachable

	lastPoll atomic.Int64 // unix nanos of the last successful claim
	sent     sentCache
}

// Healthy reports whether the worker has reached the API recently.
func (w *Worker) Healthy(now time.Time) bool {
	last := w.lastPoll.Load()
	return last != 0 && now.Sub(time.Unix(0, last)) < 3*w.Interval+30*time.Second
}

// Run polls until ctx is cancelled, finishing in-flight messages before returning.
func (w *Worker) Run(ctx context.Context) {
	backoff := w.Interval
	for {
		n, err := w.Poll(ctx)
		var wait time.Duration
		switch {
		case err != nil:
			w.Metrics.Add("parkops_notifier_poll_errors_total", "", 1)
			w.Log.Warn("claim failed", "err", err, "retry_in", backoff)
			wait = backoff
			backoff = min(backoff*2, w.MaxBackoff)
		case n == w.BatchSize:
			wait = 0 // more work is probably waiting
			backoff = w.Interval
		default:
			wait = w.Interval
			backoff = w.Interval
		}
		if wait > 0 {
			// ±20% jitter so several replicas don't poll in lockstep.
			wait = time.Duration(float64(wait) * (0.8 + 0.4*rand.Float64()))
		}
		select {
		case <-ctx.Done():
			return
		case <-time.After(wait):
		}
	}
}

// Poll claims one batch and processes it, returning the batch size.
func (w *Worker) Poll(ctx context.Context) (int, error) {
	msgs, err := w.Queue.Claim(ctx, w.BatchSize)
	if err != nil {
		return 0, err
	}
	w.lastPoll.Store(time.Now().UnixNano())
	if len(msgs) == 0 {
		return 0, nil
	}

	// Delivery uses a context detached from shutdown so a SIGTERM doesn't abandon a half-sent batch.
	sendCtx := context.WithoutCancel(ctx)
	sem := make(chan struct{}, max(1, w.Concurrency))
	var wg sync.WaitGroup
	for _, m := range msgs {
		sem <- struct{}{}
		wg.Add(1)
		go func(m outbox.Message) {
			defer wg.Done()
			defer func() { <-sem }()
			w.handle(sendCtx, m)
		}(m)
	}
	wg.Wait()
	return len(msgs), nil
}

func (w *Worker) handle(ctx context.Context, m outbox.Message) {
	log := w.Log.With("id", m.ID, "template", m.Template, "channel", m.Channel, "attempt", m.Attempt)
	labels := `channel="` + safeLabel(m.Channel) + `"`

	result := w.deliver(ctx, m, log)
	switch {
	case result.Success:
		w.Metrics.Add("parkops_notifier_sent_total", labels, 1)
	case result.Permanent:
		w.Metrics.Add("parkops_notifier_failed_total", labels+`,kind="permanent"`, 1)
		log.Error("delivery failed permanently", "err", result.Error)
	default:
		w.Metrics.Add("parkops_notifier_failed_total", labels+`,kind="transient"`, 1)
		log.Warn("delivery failed, will retry", "err", result.Error)
	}

	rctx, cancel := context.WithTimeout(ctx, 10*time.Second)
	defer cancel()
	if err := w.Queue.Report(rctx, m.ID, result); err != nil {
		// The lease will expire and the message will be re-claimed; the sent cache stops a resend.
		w.Metrics.Add("parkops_notifier_report_errors_total", "", 1)
		log.Warn("could not report result", "err", err)
	}
}

func (w *Worker) deliver(ctx context.Context, m outbox.Message, log *slog.Logger) outbox.Result {
	// At-least-once: if we already delivered this id but the ack was lost, just re-ack.
	if pid, ok := w.sent.get(m.ID); ok {
		w.Metrics.Add("parkops_notifier_deduplicated_total", "", 1)
		log.Info("already delivered; re-acknowledging")
		return outbox.Result{Success: true, ProviderMessageID: pid}
	}

	s, err := w.Senders.For(m.Channel)
	if err != nil {
		return outbox.Result{Error: err.Error(), Permanent: true}
	}
	r, err := w.Renderer.Render(m.Template, m.Channel, m.Payload)
	if err != nil {
		return outbox.Result{Error: "render: " + err.Error(), Permanent: true}
	}

	sctx, cancel := context.WithTimeout(ctx, 20*time.Second)
	defer cancel()
	pid, err := s.Send(sctx, sender.Message{ID: m.ID, Recipient: m.Recipient, Subject: r.Subject, Body: r.Body})
	if err != nil {
		return outbox.Result{Error: err.Error(), Permanent: sender.IsPermanent(err)}
	}
	w.sent.put(m.ID, pid)
	log.Info("notification delivered", "to", sender.Mask(m.Recipient), "provider_id", pid)
	return outbox.Result{Success: true, ProviderMessageID: pid}
}

func safeLabel(s string) string {
	if s == "email" || s == "sms" {
		return s
	}
	return "other"
}

// sentCache remembers recently delivered ids (bounded, FIFO eviction).
type sentCache struct {
	mu    sync.Mutex
	ids   map[int64]string
	order []int64
}

const sentCacheSize = 10_000

func (c *sentCache) get(id int64) (string, bool) {
	c.mu.Lock()
	defer c.mu.Unlock()
	pid, ok := c.ids[id]
	return pid, ok
}

func (c *sentCache) put(id int64, pid string) {
	c.mu.Lock()
	defer c.mu.Unlock()
	if c.ids == nil {
		c.ids = make(map[int64]string)
	}
	if _, ok := c.ids[id]; ok {
		return
	}
	c.ids[id] = pid
	c.order = append(c.order, id)
	if len(c.order) > sentCacheSize {
		delete(c.ids, c.order[0])
		c.order = c.order[1:]
	}
}
