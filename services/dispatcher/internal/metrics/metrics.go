// Package metrics is a tiny, dependency-free Prometheus text-format exporter covering
// request counts and latency histograms per route.
package metrics

import (
	"fmt"
	"io"
	"net/http"
	"sort"
	"strings"
	"sync"
	"time"
)

var buckets = []float64{0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5}

type key struct {
	route  string
	status int
}

type histogram struct {
	counts []uint64 // cumulative per bucket
	sum    float64
	count  uint64
}

// Registry collects HTTP metrics. The zero value is not usable; call New.
type Registry struct {
	mu       sync.Mutex
	requests map[key]uint64
	latency  map[string]*histogram
	started  time.Time
	gauges   map[string]func() float64
}

// New returns an empty registry.
func New() *Registry {
	return &Registry{
		requests: map[key]uint64{},
		latency:  map[string]*histogram{},
		started:  time.Now(),
		gauges:   map[string]func() float64{},
	}
}

// Gauge registers a value sampled at scrape time.
func (r *Registry) Gauge(name string, fn func() float64) {
	r.mu.Lock()
	defer r.mu.Unlock()
	r.gauges[name] = fn
}

// Observe records one completed request.
func (r *Registry) Observe(route string, status int, d time.Duration) {
	r.mu.Lock()
	defer r.mu.Unlock()
	r.requests[key{route, status}]++
	h, ok := r.latency[route]
	if !ok {
		h = &histogram{counts: make([]uint64, len(buckets))}
		r.latency[route] = h
	}
	s := d.Seconds()
	for i, b := range buckets {
		if s <= b {
			h.counts[i]++
		}
	}
	h.sum += s
	h.count++
}

// Handler serves the metrics in Prometheus text exposition format.
func (r *Registry) Handler() http.Handler {
	return http.HandlerFunc(func(w http.ResponseWriter, _ *http.Request) {
		w.Header().Set("Content-Type", "text/plain; version=0.0.4")
		r.write(w)
	})
}

func (r *Registry) write(w io.Writer) {
	r.mu.Lock()
	defer r.mu.Unlock()

	fmt.Fprintln(w, "# HELP dispatcher_uptime_seconds Seconds since process start.")
	fmt.Fprintln(w, "# TYPE dispatcher_uptime_seconds gauge")
	fmt.Fprintf(w, "dispatcher_uptime_seconds %.0f\n", time.Since(r.started).Seconds())

	gaugeNames := make([]string, 0, len(r.gauges))
	for n := range r.gauges {
		gaugeNames = append(gaugeNames, n)
	}
	sort.Strings(gaugeNames)
	for _, n := range gaugeNames {
		fmt.Fprintf(w, "# TYPE %s gauge\n%s %g\n", n, n, r.gauges[n]())
	}

	fmt.Fprintln(w, "# HELP dispatcher_http_requests_total HTTP requests by route and status.")
	fmt.Fprintln(w, "# TYPE dispatcher_http_requests_total counter")
	keys := make([]key, 0, len(r.requests))
	for k := range r.requests {
		keys = append(keys, k)
	}
	sort.Slice(keys, func(i, j int) bool {
		if keys[i].route != keys[j].route {
			return keys[i].route < keys[j].route
		}
		return keys[i].status < keys[j].status
	})
	for _, k := range keys {
		fmt.Fprintf(w, "dispatcher_http_requests_total{route=%q,status=\"%d\"} %d\n", k.route, k.status, r.requests[k])
	}

	fmt.Fprintln(w, "# HELP dispatcher_http_request_duration_seconds Request latency.")
	fmt.Fprintln(w, "# TYPE dispatcher_http_request_duration_seconds histogram")
	routes := make([]string, 0, len(r.latency))
	for route := range r.latency {
		routes = append(routes, route)
	}
	sort.Strings(routes)
	for _, route := range routes {
		h := r.latency[route]
		for i, b := range buckets {
			fmt.Fprintf(w, "dispatcher_http_request_duration_seconds_bucket{route=%q,le=\"%s\"} %d\n",
				route, strings.TrimRight(strings.TrimRight(fmt.Sprintf("%.3f", b), "0"), "."), h.counts[i])
		}
		fmt.Fprintf(w, "dispatcher_http_request_duration_seconds_bucket{route=%q,le=\"+Inf\"} %d\n", route, h.count)
		fmt.Fprintf(w, "dispatcher_http_request_duration_seconds_sum{route=%q} %g\n", route, h.sum)
		fmt.Fprintf(w, "dispatcher_http_request_duration_seconds_count{route=%q} %d\n", route, h.count)
	}
}
