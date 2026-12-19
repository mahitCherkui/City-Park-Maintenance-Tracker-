package worker

import (
	"context"
	"encoding/json"
	"errors"
	"io"
	"log/slog"
	"sync"
	"testing"
	"time"

	"github.com/mahitCherkui/City-Park-Maintenance-Tracker-/services/notifier/internal/metrics"
	"github.com/mahitCherkui/City-Park-Maintenance-Tracker-/services/notifier/internal/outbox"
	"github.com/mahitCherkui/City-Park-Maintenance-Tracker-/services/notifier/internal/sender"
	"github.com/mahitCherkui/City-Park-Maintenance-Tracker-/services/notifier/internal/templates"
)

type fakeQueue struct {
	mu        sync.Mutex
	batches   [][]outbox.Message
	results   map[int64]outbox.Result
	reportErr error
	claimErr  error
}

func (q *fakeQueue) Claim(context.Context, int) ([]outbox.Message, error) {
	q.mu.Lock()
	defer q.mu.Unlock()
	if q.claimErr != nil {
		return nil, q.claimErr
	}
	if len(q.batches) == 0 {
		return nil, nil
	}
	b := q.batches[0]
	q.batches = q.batches[1:]
	return b, nil
}

func (q *fakeQueue) Report(_ context.Context, id int64, r outbox.Result) error {
	q.mu.Lock()
	defer q.mu.Unlock()
	if q.results == nil {
		q.results = map[int64]outbox.Result{}
	}
	q.results[id] = r
	return q.reportErr
}

type fakeSender struct {
	mu    sync.Mutex
	sent  []sender.Message
	errOn map[int64]error
}

func (s *fakeSender) Send(_ context.Context, m sender.Message) (string, error) {
	s.mu.Lock()
	defer s.mu.Unlock()
	if err := s.errOn[m.ID]; err != nil {
		return "", err
	}
	s.sent = append(s.sent, m)
	return "p-" + m.Recipient, nil
}

func msg(id int64, channel, recipient, tmpl string) outbox.Message {
	return outbox.Message{ID: id, Channel: channel, Recipient: recipient, Template: tmpl, Attempt: 1,
		Payload: json.RawMessage(`{"trackingCode":"PK-TEST0001","category":"Lighting","parkName":"Riverside Park"}`)}
}

func newWorker(t *testing.T, q *fakeQueue, email, sms sender.Sender) *Worker {
	t.Helper()
	r, err := templates.NewRenderer("https://parks.example.org", time.UTC)
	if err != nil {
		t.Fatal(err)
	}
	return &Worker{Queue: q, Senders: sender.ByChannel{"email": email, "sms": sms}, Renderer: r, Metrics: metrics.New(),
		Log: slog.New(slog.NewTextHandler(io.Discard, nil)), BatchSize: 10, Concurrency: 3, Interval: 10 * time.Millisecond, MaxBackoff: 50 * time.Millisecond}
}

func TestPollDeliversAndReportsEachOutcome(t *testing.T) {
	email, sms := &fakeSender{errOn: map[int64]error{3: errors.New("throttled")}}, &fakeSender{
		errOn: map[int64]error{4: sender.PermanentError{Err: errors.New("opted out")}}}
	q := &fakeQueue{batches: [][]outbox.Message{{
		msg(1, "email", "a@example.com", "received"),
		msg(2, "sms", "+13035550100", "resolved"),
		msg(3, "email", "b@example.com", "assigned"),
		msg(4, "sms", "+13035550101", "assigned"),
		msg(5, "email", "c@example.com", "no_such_template"),
	}}}
	w := newWorker(t, q, email, sms)

	n, err := w.Poll(context.Background())
	if err != nil || n != 5 {
		t.Fatalf("poll: %d %v", n, err)
	}
	want := map[int64]struct{ ok, perm bool }{1: {true, false}, 2: {true, false}, 3: {false, false}, 4: {false, true}, 5: {false, true}}
	for id, w := range want {
		r := q.results[id]
		if r.Success != w.ok || r.Permanent != w.perm {
			t.Errorf("id %d: got %+v, want success=%v permanent=%v", id, r, w.ok, w.perm)
		}
	}
	if len(email.sent) != 1 || email.sent[0].Subject != "We received your report PK-TEST0001" {
		t.Fatalf("email not rendered/sent: %+v", email.sent)
	}
	if got := w.Metrics.Get("parkops_notifier_sent_total", `channel="email"`); got != 1 {
		t.Errorf("sent metric = %d", got)
	}
	if got := w.Metrics.Get("parkops_notifier_failed_total", `channel="sms",kind="permanent"`); got != 1 {
		t.Errorf("permanent metric = %d", got)
	}
}

func TestLostAckDoesNotResend(t *testing.T) {
	m := msg(7, "email", "a@example.com", "received")
	q := &fakeQueue{batches: [][]outbox.Message{{m}}, reportErr: errors.New("api restarting")}
	email := &fakeSender{}
	w := newWorker(t, q, email, &fakeSender{})

	if _, err := w.Poll(context.Background()); err != nil {
		t.Fatal(err)
	}
	// The lease expires and the API hands the same message out again.
	m.Attempt = 2
	q.reportErr = nil
	q.batches = [][]outbox.Message{{m}}
	if _, err := w.Poll(context.Background()); err != nil {
		t.Fatal(err)
	}
	if len(email.sent) != 1 {
		t.Fatalf("message was sent %d times, want 1", len(email.sent))
	}
	if !q.results[7].Success || q.results[7].ProviderMessageID != "p-a@example.com" {
		t.Fatalf("re-ack should report the original provider id: %+v", q.results[7])
	}
	if w.Metrics.Get("parkops_notifier_deduplicated_total", "") != 1 {
		t.Error("dedup not counted")
	}
}

func TestRunBacksOffWhileAPIIsDownAndHealthReflectsIt(t *testing.T) {
	q := &fakeQueue{claimErr: errors.New("connection refused")}
	w := newWorker(t, q, &fakeSender{}, &fakeSender{})
	ctx, cancel := context.WithTimeout(context.Background(), 150*time.Millisecond)
	defer cancel()
	w.Run(ctx)

	if w.Healthy(time.Now()) {
		t.Fatal("should be unhealthy before any successful poll")
	}
	errs := w.Metrics.Get("parkops_notifier_poll_errors_total", "")
	if errs < 2 || errs > 8 {
		t.Fatalf("expected a few backed-off retries in 150ms, got %d", errs)
	}

	q.claimErr = nil
	if _, err := w.Poll(context.Background()); err != nil {
		t.Fatal(err)
	}
	if !w.Healthy(time.Now()) {
		t.Fatal("should be healthy after a successful poll")
	}
}

func TestSentCacheIsBounded(t *testing.T) {
	var c sentCache
	for i := int64(0); i < sentCacheSize+5; i++ {
		c.put(i, "x")
	}
	if _, ok := c.get(0); ok {
		t.Error("oldest entry should be evicted")
	}
	if _, ok := c.get(sentCacheSize + 4); !ok {
		t.Error("newest entry missing")
	}
	if len(c.ids) != sentCacheSize {
		t.Errorf("size %d", len(c.ids))
	}
}
