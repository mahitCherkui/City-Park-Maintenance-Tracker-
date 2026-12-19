// Command parkops-load replays a storm-morning traffic burst against a ParkOps deployment and
// fails (exit 1) if latency or error thresholds are exceeded.
//
//	parkops-load --url http://localhost:8080 --rate 50 --duration 60s --p99 500ms
//
// Staff traffic is included when PARKOPS_LOAD_USER / PARKOPS_LOAD_PASSWORD are set. The API's
// per-IP submission rate limit applies to a single load generator: raise
// RateLimiting__SubmitPerMinute on the target for capacity tests, or treat 429s as expected.
// Never point this at production without telling the operations team.
package main

import (
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"flag"
	"fmt"
	"net/http"
	"os"
	"os/signal"
	"strconv"
	"strings"
	"syscall"
	"time"

	"github.com/mahitCherkui/City-Park-Maintenance-Tracker-/services/ops/internal/load"
)

func main() {
	url := flag.String("url", "http://localhost:8080", "base URL of the API or edge proxy")
	rate := flag.Float64("rate", 25, "arrival rate, requests per second")
	duration := flag.Duration("duration", 30*time.Second, "test length")
	inflight := flag.Int("max-inflight", 256, "cap on concurrent requests")
	mix := flag.String("mix", "submit=30,track=45,parks=15,staff_queue=10", "scenario weights")
	p99 := flag.Duration("p99", 0, "fail if any scenario's p99 latency exceeds this (0 = no limit)")
	maxErr := flag.Float64("max-error-rate", 0.01, "fail if any scenario's 5xx/transport error rate exceeds this")
	seed := flag.Uint64("seed", 1, "random seed for a repeatable traffic pattern")
	jsonOut := flag.Bool("json", false, "print the report as JSON")
	flag.Parse()

	weights, err := parseMix(*mix)
	if err != nil {
		fail(err)
	}
	ctx, stop := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer stop()

	token := ""
	if u := os.Getenv("PARKOPS_LOAD_USER"); u != "" {
		if token, err = login(ctx, *url, u, os.Getenv("PARKOPS_LOAD_PASSWORD")); err != nil {
			fail(fmt.Errorf("staff login: %w", err))
		}
	}

	r, err := load.NewRunner(load.Config{BaseURL: *url, Rate: *rate, Duration: *duration, MaxInFlight: *inflight,
		Mix: weights, StaffToken: token, Seed: *seed})
	if err != nil {
		fail(err)
	}
	fmt.Fprintf(os.Stderr, "load: %.0f req/s for %v against %s\n", *rate, *duration, *url)
	rep := r.Run(ctx)

	if *jsonOut {
		enc := json.NewEncoder(os.Stdout)
		enc.SetIndent("", "  ")
		_ = enc.Encode(rep)
	} else {
		fmt.Print(rep.Format())
	}
	if v := rep.Check(load.Thresholds{P99: *p99, MaxErrorRate: *maxErr}); len(v) > 0 {
		fmt.Fprintln(os.Stderr, "\nFAILED:")
		for _, line := range v {
			fmt.Fprintln(os.Stderr, "  -", line)
		}
		os.Exit(1)
	}
	fmt.Fprintln(os.Stderr, "\nPASSED")
}

func parseMix(s string) (map[string]int, error) {
	out := map[string]int{}
	for _, part := range strings.Split(s, ",") {
		k, v, ok := strings.Cut(strings.TrimSpace(part), "=")
		n, err := strconv.Atoi(v)
		if !ok || err != nil || n < 0 {
			return nil, fmt.Errorf("bad --mix entry %q (want name=weight)", part)
		}
		out[k] = n
	}
	return out, nil
}

func login(ctx context.Context, base, user, pass string) (string, error) {
	body, _ := json.Marshal(map[string]string{"username": user, "password": pass})
	req, _ := http.NewRequestWithContext(ctx, http.MethodPost, strings.TrimRight(base, "/")+"/api/auth/token", bytes.NewReader(body))
	req.Header.Set("Content-Type", "application/json")
	resp, err := http.DefaultClient.Do(req)
	if err != nil {
		return "", err
	}
	defer resp.Body.Close()
	if resp.StatusCode != http.StatusOK {
		return "", errors.New(resp.Status)
	}
	var t struct {
		AccessToken string `json:"accessToken"`
	}
	return t.AccessToken, json.NewDecoder(resp.Body).Decode(&t)
}

func fail(err error) {
	fmt.Fprintln(os.Stderr, "parkops-load:", err)
	os.Exit(2)
}
