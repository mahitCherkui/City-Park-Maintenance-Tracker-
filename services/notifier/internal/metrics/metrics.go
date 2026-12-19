// Package metrics exposes notifier counters in the Prometheus text format (stdlib only).
package metrics

import (
	"fmt"
	"net/http"
	"sort"
	"sync"
	"sync/atomic"
)

// Registry holds labelled counters plus a liveness timestamp.
type Registry struct {
	mu       sync.Mutex
	counters map[string]*atomic.Int64 // key: name{labels}
	help     map[string]string
}

// New returns an empty registry.
func New() *Registry {
	return &Registry{counters: map[string]*atomic.Int64{}, help: map[string]string{}}
}

// Describe sets the HELP text for a metric family.
func (r *Registry) Describe(name, help string) {
	r.mu.Lock()
	defer r.mu.Unlock()
	r.help[name] = help
}

// Add increments name{labels} by n. labels is a pre-formatted label set such as `channel="sms"`.
func (r *Registry) Add(name, labels string, n int64) {
	key := name
	if labels != "" {
		key += "{" + labels + "}"
	}
	r.mu.Lock()
	c, ok := r.counters[key]
	if !ok {
		c = &atomic.Int64{}
		r.counters[key] = c
	}
	r.mu.Unlock()
	c.Add(n)
}

// Get returns the current value (for tests).
func (r *Registry) Get(name, labels string) int64 {
	key := name
	if labels != "" {
		key += "{" + labels + "}"
	}
	r.mu.Lock()
	defer r.mu.Unlock()
	if c, ok := r.counters[key]; ok {
		return c.Load()
	}
	return 0
}

// ServeHTTP writes all counters.
func (r *Registry) ServeHTTP(w http.ResponseWriter, _ *http.Request) {
	r.mu.Lock()
	keys := make([]string, 0, len(r.counters))
	for k := range r.counters {
		keys = append(keys, k)
	}
	sort.Strings(keys)
	w.Header().Set("Content-Type", "text/plain; version=0.0.4")
	seen := map[string]bool{}
	for _, k := range keys {
		name := k
		for i, ch := range k {
			if ch == '{' {
				name = k[:i]
				break
			}
		}
		if !seen[name] {
			seen[name] = true
			if h := r.help[name]; h != "" {
				fmt.Fprintf(w, "# HELP %s %s\n", name, h)
			}
			fmt.Fprintf(w, "# TYPE %s counter\n", name)
		}
		fmt.Fprintf(w, "%s %d\n", k, r.counters[k].Load())
	}
	r.mu.Unlock()
}
