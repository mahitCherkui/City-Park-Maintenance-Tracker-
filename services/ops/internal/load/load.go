// Package load generates storm-morning traffic against the ParkOps API and reports latency
// percentiles per scenario.
//
// It is an open-model generator: requests start at a fixed arrival rate whether or not earlier
// ones have finished, so a slow server shows up as latency and errors instead of quietly slowing
// the test down (no coordinated omission). A cap on in-flight requests protects the client;
// arrivals dropped because of it are counted.
package load

import (
	"bytes"
	"context"
	"encoding/json"
	"fmt"
	"io"
	"math"
	"math/rand/v2"
	"net/http"
	"sort"
	"strings"
	"sync"
	"sync/atomic"
	"time"
)

// Scenario names.
const (
	Submit = "submit"
	Track  = "track"
	Parks  = "parks"
	Queue  = "staff_queue"
)

// Config describes one run.
type Config struct {
	BaseURL     string
	Rate        float64 // requests per second
	Duration    time.Duration
	MaxInFlight int
	Mix         map[string]int // relative weights per scenario
	StaffToken  string         // optional; enables the staff_queue scenario
	Seed        uint64
}

// Hotspot is a place storm damage clusters (reports near each other exercise duplicate merging).
type Hotspot struct{ Lat, Lon, SpreadMeters float64 }

// DefaultHotspots sit inside the demo parks.
var DefaultHotspots = []Hotspot{
	{40.0125, -105.2750, 60},  // Riverside west bridge
	{40.0310, -105.2900, 300}, // Summit trail
	{40.0215, -105.2625, 40},  // Oak Hollow
	{40.0065, -105.2735, 50},  // Civic Commons
}

// Storm mornings are dominated by trees and trail damage.
var stormCategories = []struct {
	Name   string
	Weight int
}{{"FallenTree", 40}, {"TrailDamage", 20}, {"Lighting", 15}, {"Irrigation", 10}, {"Litter", 10}, {"Other", 5}}

// Stats summarises one scenario.
type Stats struct {
	Scenario    string
	Count       int
	Errors      int // transport errors and 5xx
	RateLimited int // 429s (expected protection, not failures)
	Status      map[int]int
	P50, P90    time.Duration
	P99, Max    time.Duration
}

// ErrorRate is errors / count.
func (s Stats) ErrorRate() float64 {
	if s.Count == 0 {
		return 0
	}
	return float64(s.Errors) / float64(s.Count)
}

// Report is the result of a run.
type Report struct {
	Elapsed  time.Duration
	Started  int
	Dropped  int // arrivals skipped because MaxInFlight was reached
	Merged   int // submissions merged into an existing report
	Scenario map[string]*Stats
}

type sample struct {
	scenario string
	status   int
	latency  time.Duration
	err      bool
}

// Runner executes a load test.
type Runner struct {
	cfg    Config
	client *http.Client

	mu     sync.Mutex
	codes  []string // tracking codes created so far, for the track scenario
	merged atomic.Int64
}

// NewRunner validates cfg and prepares an HTTP client sized for the run.
func NewRunner(cfg Config) (*Runner, error) {
	if cfg.Rate <= 0 || cfg.Duration <= 0 {
		return nil, fmt.Errorf("rate and duration must be positive")
	}
	if cfg.MaxInFlight <= 0 {
		cfg.MaxInFlight = 256
	}
	if len(cfg.Mix) == 0 {
		cfg.Mix = map[string]int{Submit: 30, Track: 45, Parks: 15, Queue: 10}
	}
	if cfg.StaffToken == "" {
		delete(cfg.Mix, Queue)
	}
	total := 0
	for k, w := range cfg.Mix {
		switch k {
		case Submit, Track, Parks, Queue:
		default:
			return nil, fmt.Errorf("unknown scenario %q", k)
		}
		total += w
	}
	if total <= 0 {
		return nil, fmt.Errorf("mix has no positive weights")
	}
	cfg.BaseURL = strings.TrimRight(cfg.BaseURL, "/")
	tr := &http.Transport{MaxIdleConns: cfg.MaxInFlight, MaxIdleConnsPerHost: cfg.MaxInFlight, IdleConnTimeout: 30 * time.Second}
	return &Runner{cfg: cfg, client: &http.Client{Transport: tr, Timeout: 10 * time.Second}}, nil
}

// Run generates load until the duration elapses or ctx is cancelled, then waits for in-flight requests.
func (r *Runner) Run(ctx context.Context) Report {
	rng := rand.New(rand.NewPCG(r.cfg.Seed, r.cfg.Seed^0x9e3779b97f4a7c15))
	samples := make(chan sample, 1024)
	var collected []sample
	done := make(chan struct{})
	go func() {
		for s := range samples {
			collected = append(collected, s)
		}
		close(done)
	}()

	interval := time.Duration(float64(time.Second) / r.cfg.Rate)
	sem := make(chan struct{}, r.cfg.MaxInFlight)
	var wg sync.WaitGroup
	start := time.Now()
	deadline := start.Add(r.cfg.Duration)
	started, dropped := 0, 0

	ticker := time.NewTicker(interval)
	defer ticker.Stop()
loop:
	for time.Now().Before(deadline) {
		select {
		case <-ctx.Done():
			break loop
		case <-ticker.C:
		}
		scenario := r.pick(rng)
		// Pre-draw randomness on this goroutine; rand.Rand is not safe for concurrent use.
		body := r.submission(rng)
		pickCode := rng.Float64()
		select {
		case sem <- struct{}{}:
		default:
			dropped++
			continue
		}
		started++
		wg.Add(1)
		go func() {
			defer wg.Done()
			defer func() { <-sem }()
			samples <- r.do(ctx, scenario, body, pickCode)
		}()
	}
	wg.Wait()
	close(samples)
	<-done

	return Report{Elapsed: time.Since(start), Started: started, Dropped: dropped, Merged: int(r.merged.Load()), Scenario: summarise(collected)}
}

func (r *Runner) pick(rng *rand.Rand) string {
	names := make([]string, 0, len(r.cfg.Mix))
	for k := range r.cfg.Mix {
		names = append(names, k)
	}
	sort.Strings(names) // deterministic for a given seed
	total := 0
	for _, k := range names {
		total += r.cfg.Mix[k]
	}
	n := rng.IntN(total)
	for _, k := range names {
		if n < r.cfg.Mix[k] {
			return k
		}
		n -= r.cfg.Mix[k]
	}
	return names[len(names)-1]
}

func (r *Runner) submission(rng *rand.Rand) []byte {
	h := DefaultHotspots[rng.IntN(len(DefaultHotspots))]
	// Uniform point in a circle around the hotspot.
	dist := h.SpreadMeters * math.Sqrt(rng.Float64())
	theta := 2 * math.Pi * rng.Float64()
	lat := h.Lat + dist*math.Cos(theta)/111_320
	lon := h.Lon + dist*math.Sin(theta)/(111_320*math.Cos(h.Lat*math.Pi/180))

	n := rng.IntN(100)
	cat := stormCategories[len(stormCategories)-1].Name
	for _, c := range stormCategories {
		if n < c.Weight {
			cat = c.Name
			break
		}
		n -= c.Weight
	}
	b, _ := json.Marshal(map[string]any{
		"category": cat, "description": "Load test: storm damage reported near the path",
		"latitude": lat, "longitude": lon, "isSafetyHazard": rng.IntN(5) == 0,
	})
	return b
}

func (r *Runner) do(ctx context.Context, scenario string, body []byte, pick float64) sample {
	var req *http.Request
	switch scenario {
	case Submit:
		req, _ = http.NewRequestWithContext(ctx, http.MethodPost, r.cfg.BaseURL+"/api/requests", bytes.NewReader(body))
		req.Header.Set("Content-Type", "application/json")
	case Track:
		code := r.code(pick)
		if code == "" {
			code = "PK-00000000" // nothing created yet: still exercises the lookup path (404)
		}
		req, _ = http.NewRequestWithContext(ctx, http.MethodGet, r.cfg.BaseURL+"/api/requests/"+code, nil)
	case Parks:
		req, _ = http.NewRequestWithContext(ctx, http.MethodGet, r.cfg.BaseURL+"/api/parks", nil)
	case Queue:
		req, _ = http.NewRequestWithContext(ctx, http.MethodGet, r.cfg.BaseURL+"/api/staff/requests?pageSize=50", nil)
		req.Header.Set("Authorization", "Bearer "+r.cfg.StaffToken)
	}

	t0 := time.Now()
	resp, err := r.client.Do(req)
	if err != nil {
		return sample{scenario: scenario, latency: time.Since(t0), err: true}
	}
	defer resp.Body.Close()
	var payload []byte
	if scenario == Submit && resp.StatusCode/100 == 2 {
		payload, _ = io.ReadAll(io.LimitReader(resp.Body, 4096))
	} else {
		_, _ = io.Copy(io.Discard, resp.Body)
	}
	lat := time.Since(t0)

	if len(payload) > 0 {
		var res struct {
			TrackingCode string `json:"trackingCode"`
			Merged       bool   `json:"mergedWithExistingReport"`
		}
		if json.Unmarshal(payload, &res) == nil && res.TrackingCode != "" {
			if res.Merged {
				r.merged.Add(1)
			}
			r.mu.Lock()
			r.codes = append(r.codes, res.TrackingCode)
			r.mu.Unlock()
		}
	}
	return sample{scenario: scenario, status: resp.StatusCode, latency: lat, err: resp.StatusCode >= 500}
}

func (r *Runner) code(pick float64) string {
	r.mu.Lock()
	defer r.mu.Unlock()
	if len(r.codes) == 0 {
		return ""
	}
	return r.codes[int(pick*float64(len(r.codes)))%len(r.codes)]
}

func summarise(samples []sample) map[string]*Stats {
	by := map[string][]sample{}
	for _, s := range samples {
		by[s.scenario] = append(by[s.scenario], s)
	}
	out := map[string]*Stats{}
	for name, list := range by {
		st := &Stats{Scenario: name, Count: len(list), Status: map[int]int{}}
		lats := make([]time.Duration, 0, len(list))
		for _, s := range list {
			if s.err {
				st.Errors++
			}
			if s.status == http.StatusTooManyRequests {
				st.RateLimited++
			}
			if s.status != 0 {
				st.Status[s.status]++
			}
			lats = append(lats, s.latency)
		}
		sort.Slice(lats, func(i, j int) bool { return lats[i] < lats[j] })
		st.P50, st.P90, st.P99 = Percentile(lats, 50), Percentile(lats, 90), Percentile(lats, 99)
		st.Max = lats[len(lats)-1]
		out[name] = st
	}
	return out
}

// Percentile returns the nearest-rank percentile of sorted durations.
func Percentile(sorted []time.Duration, p float64) time.Duration {
	if len(sorted) == 0 {
		return 0
	}
	rank := int(math.Ceil(p/100*float64(len(sorted)))) - 1
	return sorted[max(0, min(rank, len(sorted)-1))]
}

// Thresholds are pass/fail criteria for CI.
type Thresholds struct {
	P99          time.Duration
	MaxErrorRate float64
}

// Check returns the list of threshold violations (empty means pass).
func (rep Report) Check(t Thresholds) []string {
	var v []string
	names := make([]string, 0, len(rep.Scenario))
	for k := range rep.Scenario {
		names = append(names, k)
	}
	sort.Strings(names)
	for _, k := range names {
		s := rep.Scenario[k]
		if t.P99 > 0 && s.P99 > t.P99 {
			v = append(v, fmt.Sprintf("%s p99 %v > %v", k, s.P99.Round(time.Millisecond), t.P99))
		}
		if s.ErrorRate() > t.MaxErrorRate {
			v = append(v, fmt.Sprintf("%s error rate %.2f%% > %.2f%%", k, 100*s.ErrorRate(), 100*t.MaxErrorRate))
		}
	}
	if rep.Started > 0 && float64(rep.Dropped)/float64(rep.Started+rep.Dropped) > 0.01 {
		v = append(v, fmt.Sprintf("%d arrivals dropped at the in-flight cap: the server could not keep up", rep.Dropped))
	}
	return v
}

// Format renders the report as a table.
func (rep Report) Format() string {
	var b strings.Builder
	fmt.Fprintf(&b, "%d requests in %v (%.1f req/s), %d dropped, %d submissions merged as duplicates\n\n",
		rep.Started, rep.Elapsed.Round(time.Millisecond), float64(rep.Started)/rep.Elapsed.Seconds(), rep.Dropped, rep.Merged)
	fmt.Fprintf(&b, "%-12s %7s %7s %6s %9s %9s %9s %9s  %s\n", "scenario", "count", "errors", "429s", "p50", "p90", "p99", "max", "status codes")
	names := make([]string, 0, len(rep.Scenario))
	for k := range rep.Scenario {
		names = append(names, k)
	}
	sort.Strings(names)
	for _, k := range names {
		s := rep.Scenario[k]
		codes := make([]string, 0, len(s.Status))
		for c, n := range s.Status {
			codes = append(codes, fmt.Sprintf("%d×%d", c, n))
		}
		sort.Strings(codes)
		fmt.Fprintf(&b, "%-12s %7d %7d %6d %9v %9v %9v %9v  %s\n", k, s.Count, s.Errors, s.RateLimited,
			s.P50.Round(100*time.Microsecond), s.P90.Round(100*time.Microsecond), s.P99.Round(100*time.Microsecond), s.Max.Round(100*time.Microsecond), strings.Join(codes, " "))
	}
	return b.String()
}
