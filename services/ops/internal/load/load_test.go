package load

import (
	"context"
	"encoding/json"
	"fmt"
	"net/http"
	"net/http/httptest"
	"strings"
	"sync/atomic"
	"testing"
	"time"
)

// fakeAPI mimics the endpoints the generator calls.
func fakeAPI(t *testing.T, submitStatus int, delay time.Duration) (*httptest.Server, *atomic.Int64) {
	t.Helper()
	var n atomic.Int64
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		time.Sleep(delay)
		switch {
		case r.Method == http.MethodPost && r.URL.Path == "/api/requests":
			var body map[string]any
			if err := json.NewDecoder(r.Body).Decode(&body); err != nil || body["category"] == "" {
				http.Error(w, "bad", http.StatusBadRequest)
				return
			}
			if submitStatus != http.StatusCreated {
				w.WriteHeader(submitStatus)
				return
			}
			i := n.Add(1)
			w.WriteHeader(http.StatusCreated)
			fmt.Fprintf(w, `{"trackingCode":"PK-%08d","mergedWithExistingReport":%t}`, i, i%3 == 0)
		case strings.HasPrefix(r.URL.Path, "/api/requests/PK-"):
			_, _ = w.Write([]byte(`{}`))
		case r.URL.Path == "/api/parks":
			_, _ = w.Write([]byte(`[]`))
		case r.URL.Path == "/api/staff/requests":
			if r.Header.Get("Authorization") != "Bearer tok" {
				w.WriteHeader(http.StatusUnauthorized)
				return
			}
			_, _ = w.Write([]byte(`{"items":[]}`))
		default:
			http.NotFound(w, r)
		}
	}))
	t.Cleanup(srv.Close)
	return srv, &n
}

func TestRunProducesPerScenarioStatsAndTracksCreatedCodes(t *testing.T) {
	srv, created := fakeAPI(t, http.StatusCreated, 0)
	r, err := NewRunner(Config{BaseURL: srv.URL + "/", Rate: 400, Duration: 500 * time.Millisecond, StaffToken: "tok", Seed: 7})
	if err != nil {
		t.Fatal(err)
	}
	rep := r.Run(context.Background())

	if rep.Started < 100 {
		t.Fatalf("expected ~200 requests, got %d", rep.Started)
	}
	for _, name := range []string{Submit, Track, Parks, Queue} {
		s := rep.Scenario[name]
		if s == nil || s.Count == 0 {
			t.Fatalf("scenario %s missing: %+v", name, rep.Scenario)
		}
		if s.Errors != 0 {
			t.Errorf("%s had %d errors: %v", name, s.Errors, s.Status)
		}
		if s.P50 > s.P99 || s.P99 > s.Max {
			t.Errorf("%s percentiles out of order: %v %v %v", name, s.P50, s.P99, s.Max)
		}
	}
	if int64(rep.Scenario[Submit].Count) != created.Load() {
		t.Errorf("submissions %d != created %d", rep.Scenario[Submit].Count, created.Load())
	}
	if rep.Merged == 0 {
		t.Error("merged submissions should be counted")
	}
	if len(rep.Check(Thresholds{P99: time.Second, MaxErrorRate: 0})) != 0 {
		t.Errorf("fast clean run should pass: %v", rep.Check(Thresholds{P99: time.Second}))
	}
	if !strings.Contains(rep.Format(), "staff_queue") {
		t.Error("table missing scenario")
	}
}

func TestServerErrorsAndSlowResponsesFailThresholdsButRateLimitsDoNot(t *testing.T) {
	broken, _ := fakeAPI(t, http.StatusInternalServerError, 0)
	r, _ := NewRunner(Config{BaseURL: broken.URL, Rate: 200, Duration: 300 * time.Millisecond, Mix: map[string]int{Submit: 1}})
	if v := r.Run(context.Background()).Check(Thresholds{MaxErrorRate: 0.01}); len(v) == 0 {
		t.Fatal("5xx responses should fail the error-rate threshold")
	}

	limited, _ := fakeAPI(t, http.StatusTooManyRequests, 0)
	r, _ = NewRunner(Config{BaseURL: limited.URL, Rate: 200, Duration: 300 * time.Millisecond, Mix: map[string]int{Submit: 1}})
	rep := r.Run(context.Background())
	if rep.Scenario[Submit].RateLimited == 0 || len(rep.Check(Thresholds{MaxErrorRate: 0})) != 0 {
		t.Fatalf("429s are protection working, not errors: %+v %v", rep.Scenario[Submit], rep.Check(Thresholds{}))
	}

	slow, _ := fakeAPI(t, http.StatusCreated, 30*time.Millisecond)
	r, _ = NewRunner(Config{BaseURL: slow.URL, Rate: 100, Duration: 300 * time.Millisecond, Mix: map[string]int{Parks: 1}})
	if v := r.Run(context.Background()).Check(Thresholds{P99: 5 * time.Millisecond, MaxErrorRate: 1}); len(v) == 0 {
		t.Fatal("slow responses should fail the p99 threshold")
	}
}

func TestInFlightCapDropsArrivalsInsteadOfQueueing(t *testing.T) {
	slow, _ := fakeAPI(t, http.StatusCreated, 200*time.Millisecond)
	r, _ := NewRunner(Config{BaseURL: slow.URL, Rate: 200, Duration: 300 * time.Millisecond, MaxInFlight: 5, Mix: map[string]int{Parks: 1}})
	rep := r.Run(context.Background())
	if rep.Dropped == 0 {
		t.Fatal("expected arrivals to be dropped at the cap")
	}
	found := false
	for _, v := range rep.Check(Thresholds{MaxErrorRate: 1}) {
		found = found || strings.Contains(v, "dropped")
	}
	if !found {
		t.Error("dropping arrivals should fail the run")
	}
}

func TestConfigValidationAndStaffScenarioNeedsToken(t *testing.T) {
	if _, err := NewRunner(Config{Rate: 0, Duration: time.Second}); err == nil {
		t.Error("zero rate should be rejected")
	}
	if _, err := NewRunner(Config{Rate: 1, Duration: time.Second, Mix: map[string]int{"delete_everything": 1}}); err == nil {
		t.Error("unknown scenario should be rejected")
	}
	r, err := NewRunner(Config{Rate: 1, Duration: time.Second})
	if err != nil {
		t.Fatal(err)
	}
	if _, ok := r.cfg.Mix[Queue]; ok {
		t.Error("staff scenario must be dropped without a token")
	}
}

func TestPercentileNearestRank(t *testing.T) {
	var d []time.Duration
	for i := 1; i <= 100; i++ {
		d = append(d, time.Duration(i)*time.Millisecond)
	}
	if Percentile(d, 50) != 50*time.Millisecond || Percentile(d, 99) != 99*time.Millisecond || Percentile(d, 100) != 100*time.Millisecond {
		t.Fatalf("got %v %v %v", Percentile(d, 50), Percentile(d, 99), Percentile(d, 100))
	}
	if Percentile(nil, 99) != 0 {
		t.Fatal("empty input")
	}
}
