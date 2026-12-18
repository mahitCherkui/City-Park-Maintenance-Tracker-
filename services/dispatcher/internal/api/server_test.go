package api

import (
	"bytes"
	"encoding/json"
	"io"
	"log/slog"
	"net/http"
	"net/http/httptest"
	"strings"
	"testing"
)

func newTestServer(t *testing.T) *httptest.Server {
	t.Helper()
	s := New(slog.New(slog.NewTextHandler(io.Discard, nil)), "test")
	s.SetReady(true)
	ts := httptest.NewServer(s.Handler())
	t.Cleanup(ts.Close)
	return ts
}

func post(t *testing.T, url, body string) *http.Response {
	t.Helper()
	resp, err := http.Post(url, "application/json", bytes.NewBufferString(body))
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { resp.Body.Close() })
	return resp
}

func TestOptimizeEndpoint(t *testing.T) {
	ts := newTestServer(t)
	resp := post(t, ts.URL+"/v1/routes/optimize", `{
		"depot": {"lat": 40.01, "lon": -105.27},
		"start_at": "2026-06-01T07:00:00Z",
		"shift_minutes": 480,
		"speed_kmh": 25,
		"return_to_depot": true,
		"stops": [
			{"id": "a", "lat": 40.012, "lon": -105.272, "priority": 50, "service_minutes": 30},
			{"id": "b", "lat": 40.020, "lon": -105.265, "priority": 90, "service_minutes": 45, "due_at": "2026-06-01T08:00:00Z"}
		]
	}`)
	if resp.StatusCode != http.StatusOK {
		b, _ := io.ReadAll(resp.Body)
		t.Fatalf("status %d: %s", resp.StatusCode, b)
	}
	if resp.Header.Get(correlationHeader) == "" {
		t.Fatal("missing correlation id header")
	}
	var plan struct {
		Stops []struct {
			ID string `json:"id"`
		} `json:"stops"`
		Algorithm string `json:"algorithm"`
	}
	if err := json.NewDecoder(resp.Body).Decode(&plan); err != nil {
		t.Fatal(err)
	}
	if len(plan.Stops) != 2 || plan.Algorithm == "" {
		t.Fatalf("unexpected plan: %+v", plan)
	}
}

func TestOptimizeValidationIs422(t *testing.T) {
	ts := newTestServer(t)
	resp := post(t, ts.URL+"/v1/routes/optimize", `{"depot":{"lat":999,"lon":0},"start_at":"2026-06-01T07:00:00Z","shift_minutes":480}`)
	if resp.StatusCode != http.StatusUnprocessableEntity {
		t.Fatalf("expected 422, got %d", resp.StatusCode)
	}
	if ct := resp.Header.Get("Content-Type"); !strings.HasPrefix(ct, "application/problem+json") {
		t.Fatalf("expected problem+json, got %s", ct)
	}
}

func TestMalformedAndUnknownFieldsAre400(t *testing.T) {
	ts := newTestServer(t)
	for _, body := range []string{`{not json`, `{"eps_meters": 10, "min_points": 2, "bogus": true}`} {
		if resp := post(t, ts.URL+"/v1/hotspots", body); resp.StatusCode != http.StatusBadRequest {
			t.Fatalf("expected 400 for %s, got %d", body, resp.StatusCode)
		}
	}
}

func TestHotspotsEndpoint(t *testing.T) {
	ts := newTestServer(t)
	resp := post(t, ts.URL+"/v1/hotspots", `{"eps_meters": 100, "min_points": 2, "points": [
		{"id":"1","lat":40.0100,"lon":-105.2700,"weight":1},
		{"id":"2","lat":40.0101,"lon":-105.2701,"weight":1},
		{"id":"3","lat":40.0500,"lon":-105.2000,"weight":1}
	]}`)
	if resp.StatusCode != http.StatusOK {
		t.Fatalf("status %d", resp.StatusCode)
	}
	var res struct {
		Hotspots   []json.RawMessage `json:"hotspots"`
		NoiseCount int               `json:"noise_count"`
	}
	_ = json.NewDecoder(resp.Body).Decode(&res)
	if len(res.Hotspots) != 1 || res.NoiseCount != 1 {
		t.Fatalf("unexpected: %+v", res)
	}
}

func TestReadinessAndMetrics(t *testing.T) {
	s := New(slog.New(slog.NewTextHandler(io.Discard, nil)), "test")
	ts := httptest.NewServer(s.Handler())
	defer ts.Close()

	resp, _ := http.Get(ts.URL + "/readyz")
	resp.Body.Close()
	if resp.StatusCode != http.StatusServiceUnavailable {
		t.Fatalf("expected 503 before ready, got %d", resp.StatusCode)
	}
	s.SetReady(true)
	resp, _ = http.Get(ts.URL + "/readyz")
	resp.Body.Close()
	if resp.StatusCode != http.StatusOK {
		t.Fatalf("expected 200 when ready, got %d", resp.StatusCode)
	}

	resp, _ = http.Get(ts.URL + "/metrics")
	b, _ := io.ReadAll(resp.Body)
	resp.Body.Close()
	if !strings.Contains(string(b), `dispatcher_http_requests_total{route="GET /readyz",status="503"} 1`) {
		t.Fatalf("metrics missing readyz counter:\n%s", b)
	}
}
