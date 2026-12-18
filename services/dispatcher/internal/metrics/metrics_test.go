package metrics

import (
	"net/http/httptest"
	"strings"
	"testing"
	"time"
)

func TestExposition(t *testing.T) {
	r := New()
	r.Gauge("dispatcher_inflight", func() float64 { return 2 })
	r.Observe("POST /v1/routes/optimize", 200, 30*time.Millisecond)
	r.Observe("POST /v1/routes/optimize", 422, 2*time.Millisecond)

	rec := httptest.NewRecorder()
	r.Handler().ServeHTTP(rec, httptest.NewRequest("GET", "/metrics", nil))
	body := rec.Body.String()

	for _, want := range []string{
		`dispatcher_http_requests_total{route="POST /v1/routes/optimize",status="200"} 1`,
		`dispatcher_http_requests_total{route="POST /v1/routes/optimize",status="422"} 1`,
		`dispatcher_http_request_duration_seconds_bucket{route="POST /v1/routes/optimize",le="0.05"} 2`,
		`dispatcher_http_request_duration_seconds_bucket{route="POST /v1/routes/optimize",le="0.025"} 1`,
		`dispatcher_http_request_duration_seconds_count{route="POST /v1/routes/optimize"} 2`,
		`dispatcher_inflight 2`,
	} {
		if !strings.Contains(body, want) {
			t.Errorf("missing %q in:\n%s", want, body)
		}
	}
}
