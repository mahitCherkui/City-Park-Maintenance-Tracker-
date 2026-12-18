package routing

import (
	"context"
	"fmt"
	"math/rand"
	"testing"
	"time"

	"github.com/mahitCherkui/City-Park-Maintenance-Tracker-/services/dispatcher/internal/geo"
)

var start = time.Date(2026, 6, 1, 7, 0, 0, 0, time.UTC)

func baseRequest(stops ...Stop) Request {
	return Request{
		Depot:         geo.Point{Lat: 40.0100, Lon: -105.2700},
		StartAt:       start,
		ShiftMinutes:  480,
		SpeedKmh:      25,
		ReturnToDepot: true,
		Stops:         stops,
	}
}

func TestEmptyRequestReturnsEmptyPlan(t *testing.T) {
	p, err := Optimize(context.Background(), baseRequest())
	if err != nil {
		t.Fatal(err)
	}
	if len(p.Stops) != 0 || len(p.Dropped) != 0 {
		t.Fatalf("expected empty plan, got %+v", p)
	}
}

func TestVisitsCollinearStopsInOrder(t *testing.T) {
	// Stops strung east of the depot along one line: the optimal open route visits them in order.
	var stops []Stop
	for i := 4; i >= 1; i-- { // deliberately shuffled input order
		stops = append(stops, Stop{ID: fmt.Sprint(i), Lat: 40.0100, Lon: -105.2700 + float64(i)*0.01, Priority: 30, ServiceMinutes: 10})
	}
	req := baseRequest(stops...)
	req.ReturnToDepot = false

	p, err := Optimize(context.Background(), req)
	if err != nil {
		t.Fatal(err)
	}
	got := ""
	for _, s := range p.Stops {
		got += s.ID
	}
	if got != "1234" {
		t.Fatalf("expected order 1234, got %s", got)
	}
}

func TestDropsLowestPriorityWhenShiftIsFull(t *testing.T) {
	req := baseRequest(
		Stop{ID: "urgent", Lat: 40.011, Lon: -105.271, Priority: 95, ServiceMinutes: 200},
		Stop{ID: "routine", Lat: 40.012, Lon: -105.272, Priority: 10, ServiceMinutes: 200},
		Stop{ID: "important", Lat: 40.013, Lon: -105.273, Priority: 70, ServiceMinutes: 200},
	)
	p, err := Optimize(context.Background(), req)
	if err != nil {
		t.Fatal(err)
	}
	if len(p.Dropped) != 1 || p.Dropped[0].ID != "routine" {
		t.Fatalf("expected routine to be dropped, got %+v", p.Dropped)
	}
	if p.TotalMinutes > req.ShiftMinutes {
		t.Fatalf("plan exceeds shift: %.1f > %.1f", p.TotalMinutes, req.ShiftMinutes)
	}
}

func TestSlaCriticalStopIsServedFirst(t *testing.T) {
	due := start.Add(20 * time.Minute)
	req := baseRequest(
		// Nearby, no deadline.
		Stop{ID: "near", Lat: 40.0105, Lon: -105.2705, Priority: 20, ServiceMinutes: 60},
		// Farther, but due soon and high priority.
		Stop{ID: "hazard", Lat: 40.0200, Lon: -105.2700, Priority: 90, ServiceMinutes: 30, DueAt: &due},
	)
	p, err := Optimize(context.Background(), req)
	if err != nil {
		t.Fatal(err)
	}
	if p.Stops[0].ID != "hazard" {
		t.Fatalf("expected hazard first, got %s", p.Stops[0].ID)
	}
	if p.Stops[0].Late {
		t.Fatalf("hazard should be reached before %v, arrived %v", due, p.Stops[0].ArriveAt)
	}
}

func TestScheduleIsConsistent(t *testing.T) {
	rng := rand.New(rand.NewSource(42))
	req := randomRequest(rng, 40)
	p, err := Optimize(context.Background(), req)
	if err != nil {
		t.Fatal(err)
	}
	if len(p.Stops)+len(p.Dropped) != len(req.Stops) {
		t.Fatalf("every stop must be planned or dropped: %d + %d != %d", len(p.Stops), len(p.Dropped), len(req.Stops))
	}
	prevDepart := start
	for i, s := range p.Stops {
		if s.Sequence != i+1 {
			t.Fatalf("sequence gap at %d", i)
		}
		if s.ArriveAt.Before(prevDepart) {
			t.Fatalf("stop %s arrives before previous departure", s.ID)
		}
		if !s.DepartAt.After(s.ArriveAt) && !s.DepartAt.Equal(s.ArriveAt) {
			t.Fatalf("stop %s departs before arriving", s.ID)
		}
		prevDepart = s.DepartAt
	}
	if p.TotalMinutes > req.ShiftMinutes+0.1 {
		t.Fatalf("plan exceeds shift: %.1f", p.TotalMinutes)
	}
}

func TestImprovementBeatsInsertionOrder(t *testing.T) {
	rng := rand.New(rand.NewSource(7))
	req := randomRequest(rng, 25)
	req.ShiftMinutes = 1440 // everything fits; compare pure route quality
	for i := range req.Stops {
		req.Stops[i].ServiceMinutes = 5
		req.Stops[i].Priority = 50
	}

	p, err := Optimize(context.Background(), req)
	if err != nil {
		t.Fatal(err)
	}

	// Naive: visit in input order.
	o := newOptimizer(&req)
	naive := make([]int, len(req.Stops))
	for i := range naive {
		naive[i] = i + 1
	}
	if p.TotalKm >= o.eval(naive).km {
		t.Fatalf("optimized %.2fkm should beat naive %.2fkm", p.TotalKm, o.eval(naive).km)
	}
}

func TestValidation(t *testing.T) {
	cases := map[string]func(*Request){
		"bad depot":     func(r *Request) { r.Depot.Lat = 100 },
		"no start":      func(r *Request) { r.StartAt = time.Time{} },
		"zero shift":    func(r *Request) { r.ShiftMinutes = 0 },
		"crazy speed":   func(r *Request) { r.SpeedKmh = 500 },
		"duplicate ids": func(r *Request) { r.Stops = append(r.Stops, r.Stops[0]) },
		"bad priority":  func(r *Request) { r.Stops[0].Priority = 101 },
		"missing id":    func(r *Request) { r.Stops[0].ID = "" },
	}
	for name, mutate := range cases {
		t.Run(name, func(t *testing.T) {
			req := baseRequest(Stop{ID: "a", Lat: 40.01, Lon: -105.27, Priority: 10, ServiceMinutes: 5})
			mutate(&req)
			_, err := Optimize(context.Background(), req)
			if !IsValidation(err) {
				t.Fatalf("expected validation error, got %v", err)
			}
		})
	}
}

func TestRelocate(t *testing.T) {
	src := []int{1, 2, 3, 4}
	dst := make([]int, 4)
	relocate(dst, src, 0, 3)
	if fmt.Sprint(dst) != "[2 3 4 1]" {
		t.Fatalf("got %v", dst)
	}
	relocate(dst, src, 3, 0)
	if fmt.Sprint(dst) != "[4 1 2 3]" {
		t.Fatalf("got %v", dst)
	}
	relocate(dst, src, 1, 2)
	if fmt.Sprint(dst) != "[1 3 2 4]" {
		t.Fatalf("got %v", dst)
	}
}

func randomRequest(rng *rand.Rand, n int) Request {
	req := baseRequest()
	for i := 0; i < n; i++ {
		s := Stop{
			ID:             fmt.Sprintf("s%02d", i),
			Lat:            40.0 + rng.Float64()*0.04,
			Lon:            -105.30 + rng.Float64()*0.06,
			Priority:       rng.Intn(101),
			ServiceMinutes: float64(10 + rng.Intn(50)),
		}
		if rng.Intn(3) == 0 {
			due := start.Add(time.Duration(30+rng.Intn(400)) * time.Minute)
			s.DueAt = &due
		}
		req.Stops = append(req.Stops, s)
	}
	return req
}

func BenchmarkOptimize100(b *testing.B) {
	rng := rand.New(rand.NewSource(1))
	req := randomRequest(rng, 100)
	req.ShiftMinutes = 1440
	b.ResetTimer()
	for i := 0; i < b.N; i++ {
		if _, err := Optimize(context.Background(), req); err != nil {
			b.Fatal(err)
		}
	}
}
