// Package api exposes the dispatcher's HTTP interface.
package api

import (
	"context"
	"encoding/json"
	"errors"
	"log/slog"
	"net/http"
	"runtime/debug"
	"sync/atomic"
	"time"

	"github.com/mahitCherkui/City-Park-Maintenance-Tracker-/services/dispatcher/internal/hotspot"
	"github.com/mahitCherkui/City-Park-Maintenance-Tracker-/services/dispatcher/internal/metrics"
	"github.com/mahitCherkui/City-Park-Maintenance-Tracker-/services/dispatcher/internal/routing"
)

const (
	maxBodyBytes      = 4 << 20
	optimizeBudget    = 3 * time.Second
	correlationHeader = "X-Correlation-ID"
)

// Server wires handlers, middleware and metrics.
type Server struct {
	log      *slog.Logger
	metrics  *metrics.Registry
	inflight atomic.Int64
	ready    atomic.Bool
	version  string
}

// New constructs a Server. Call SetReady(true) once startup is complete.
func New(log *slog.Logger, version string) *Server {
	s := &Server{log: log, metrics: metrics.New(), version: version}
	s.metrics.Gauge("dispatcher_inflight_requests", func() float64 { return float64(s.inflight.Load()) })
	return s
}

// SetReady toggles the readiness probe (false during graceful shutdown).
func (s *Server) SetReady(v bool) { s.ready.Store(v) }

// Handler returns the root HTTP handler.
func (s *Server) Handler() http.Handler {
	mux := http.NewServeMux()
	s.route(mux, "POST /v1/routes/optimize", s.handleOptimize)
	s.route(mux, "POST /v1/hotspots", s.handleHotspots)
	s.route(mux, "GET /healthz", func(w http.ResponseWriter, _ *http.Request) {
		writeJSON(w, http.StatusOK, map[string]string{"status": "ok", "version": s.version})
	})
	s.route(mux, "GET /readyz", func(w http.ResponseWriter, _ *http.Request) {
		if !s.ready.Load() {
			writeJSON(w, http.StatusServiceUnavailable, map[string]string{"status": "draining"})
			return
		}
		writeJSON(w, http.StatusOK, map[string]string{"status": "ready"})
	})
	mux.Handle("GET /metrics", s.metrics.Handler())
	return mux
}

func (s *Server) route(mux *http.ServeMux, pattern string, h http.HandlerFunc) {
	mux.Handle(pattern, s.instrument(pattern, h))
}

type statusRecorder struct {
	http.ResponseWriter
	status int
}

func (r *statusRecorder) WriteHeader(code int) {
	r.status = code
	r.ResponseWriter.WriteHeader(code)
}

// instrument adds correlation ids, panic recovery, structured access logs and metrics.
func (s *Server) instrument(route string, next http.HandlerFunc) http.Handler {
	return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		start := time.Now()
		s.inflight.Add(1)
		defer s.inflight.Add(-1)

		cid := r.Header.Get(correlationHeader)
		if cid == "" || len(cid) > 64 {
			cid = newID()
		}
		w.Header().Set(correlationHeader, cid)
		rec := &statusRecorder{ResponseWriter: w, status: http.StatusOK}

		defer func() {
			if p := recover(); p != nil {
				s.log.Error("panic", "route", route, "panic", p, "stack", string(debug.Stack()), "correlation_id", cid)
				writeProblem(rec, http.StatusInternalServerError, "internal error", "")
			}
			d := time.Since(start)
			s.metrics.Observe(route, rec.status, d)
			if route != "GET /healthz" && route != "GET /readyz" {
				s.log.Info("request", "route", route, "status", rec.status, "duration_ms", d.Milliseconds(), "correlation_id", cid)
			}
		}()

		r.Body = http.MaxBytesReader(rec, r.Body, maxBodyBytes)
		next(rec, r)
	})
}

func (s *Server) handleOptimize(w http.ResponseWriter, r *http.Request) {
	var req routing.Request
	if !decode(w, r, &req) {
		return
	}
	ctx, cancel := context.WithTimeout(r.Context(), optimizeBudget)
	defer cancel()

	plan, err := routing.Optimize(ctx, req)
	switch {
	case routing.IsValidation(err):
		writeProblem(w, http.StatusUnprocessableEntity, "invalid route request", err.Error())
	case err != nil:
		s.log.Error("optimize failed", "err", err)
		writeProblem(w, http.StatusInternalServerError, "optimization failed", "")
	default:
		writeJSON(w, http.StatusOK, plan)
	}
}

func (s *Server) handleHotspots(w http.ResponseWriter, r *http.Request) {
	var req hotspot.Request
	if !decode(w, r, &req) {
		return
	}
	res, err := hotspot.Find(req)
	switch {
	case errors.Is(err, hotspot.ErrInvalid):
		writeProblem(w, http.StatusUnprocessableEntity, "invalid hotspot request", err.Error())
	case err != nil:
		s.log.Error("hotspots failed", "err", err)
		writeProblem(w, http.StatusInternalServerError, "clustering failed", "")
	default:
		writeJSON(w, http.StatusOK, res)
	}
}

func decode(w http.ResponseWriter, r *http.Request, dst any) bool {
	dec := json.NewDecoder(r.Body)
	dec.DisallowUnknownFields()
	if err := dec.Decode(dst); err != nil {
		var tooBig *http.MaxBytesError
		if errors.As(err, &tooBig) {
			writeProblem(w, http.StatusRequestEntityTooLarge, "request body too large", "")
			return false
		}
		writeProblem(w, http.StatusBadRequest, "malformed JSON", err.Error())
		return false
	}
	return true
}

func writeJSON(w http.ResponseWriter, status int, v any) {
	w.Header().Set("Content-Type", "application/json")
	w.WriteHeader(status)
	_ = json.NewEncoder(w).Encode(v)
}

// writeProblem writes an RFC 7807 problem document, matching the .NET API's error shape.
func writeProblem(w http.ResponseWriter, status int, title, detail string) {
	w.Header().Set("Content-Type", "application/problem+json")
	w.WriteHeader(status)
	body := map[string]any{"status": status, "title": title}
	if detail != "" {
		body["detail"] = detail
	}
	_ = json.NewEncoder(w).Encode(body)
}
