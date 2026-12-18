package routing

import (
	"context"
	"math"
	"sort"
	"time"

	"github.com/mahitCherkui/City-Park-Maintenance-Tracker-/services/dispatcher/internal/geo"
)

// Tunables for the objective function. Travel time is the base cost; lateness against
// an SLA is penalised in proportion to priority, and a small completion-time term pulls
// high-priority work earlier in the day even when nothing is due.
const (
	latePenaltyPerMinute  = 4.0
	completionWeight      = 0.002
	improvementEpsilon    = 1e-6
	maxImprovementRounds  = 60
	reasonExceedsShift    = "exceeds_shift"
	algorithmName         = "priority-insertion+2opt+relocate"
)

// optimizer holds the precomputed problem for a single request.
type optimizer struct {
	req      *Request
	n        int         // number of stops; node 0 is the depot, stops are 1..n
	km       [][]float64 // symmetric distance matrix in km
	minPerKm float64
	service  []float64 // service minutes by node
	priority []float64 // priority by node
	dueMin   []float64 // minutes after StartAt by node, +Inf if none
}

// Optimize plans the route. It honours ctx cancellation between improvement rounds and
// always returns a feasible plan (possibly with dropped stops).
func Optimize(ctx context.Context, req Request) (Plan, error) {
	if err := req.Validate(); err != nil {
		return Plan{}, err
	}
	if len(req.Stops) == 0 {
		return Plan{Stops: []PlannedStop{}, Dropped: []Dropped{}, Algorithm: algorithmName}, nil
	}

	o := newOptimizer(&req)
	route, dropped := o.construct()
	route = o.improve(ctx, route)
	route, dropped = o.reinsert(route, dropped)
	return o.toPlan(route, dropped), nil
}

func newOptimizer(req *Request) *optimizer {
	n := len(req.Stops)
	pts := make([]geo.Point, n+1)
	pts[0] = req.Depot
	o := &optimizer{
		req:      req,
		n:        n,
		minPerKm: 60 / req.SpeedKmh,
		service:  make([]float64, n+1),
		priority: make([]float64, n+1),
		dueMin:   make([]float64, n+1),
	}
	o.dueMin[0] = math.Inf(1)
	for i, s := range req.Stops {
		pts[i+1] = geo.Point{Lat: s.Lat, Lon: s.Lon}
		o.service[i+1] = s.ServiceMinutes
		o.priority[i+1] = float64(s.Priority)
		o.dueMin[i+1] = math.Inf(1)
		if s.DueAt != nil {
			o.dueMin[i+1] = s.DueAt.Sub(req.StartAt).Minutes()
		}
	}
	o.km = make([][]float64, n+1)
	for i := range o.km {
		o.km[i] = make([]float64, n+1)
	}
	for i := 0; i <= n; i++ {
		for j := i + 1; j <= n; j++ {
			d := geo.HaversineMeters(pts[i], pts[j]) / 1000
			o.km[i][j], o.km[j][i] = d, d
		}
	}
	return o
}

// eval walks a route (stop node indices, depot implicit at the start and optionally end).
type evalResult struct {
	cost     float64
	minutes  float64
	km       float64
	feasible bool
}

func (o *optimizer) eval(route []int) evalResult {
	var t, km, cost float64
	prev := 0
	for _, node := range route {
		leg := o.km[prev][node]
		km += leg
		t += leg * o.minPerKm
		if late := t - o.dueMin[node]; late > 0 {
			cost += late * latePenaltyPerMinute * (1 + o.priority[node]/25)
		}
		cost += t * o.priority[node] * completionWeight
		t += o.service[node]
		prev = node
	}
	if o.req.ReturnToDepot && len(route) > 0 {
		leg := o.km[prev][0]
		km += leg
		t += leg * o.minPerKm
	}
	cost += km * o.minPerKm
	return evalResult{cost: cost, minutes: t, km: km, feasible: t <= o.req.ShiftMinutes+1e-9}
}

// construct performs priority-ordered cheapest insertion. Higher-priority stops claim
// shift capacity first; stops that cannot be inserted feasibly are dropped.
func (o *optimizer) construct() ([]int, []int) {
	order := make([]int, o.n)
	for i := range order {
		order[i] = i + 1
	}
	sort.SliceStable(order, func(a, b int) bool {
		pa, pb := o.priority[order[a]], o.priority[order[b]]
		if pa != pb {
			return pa > pb
		}
		return o.dueMin[order[a]] < o.dueMin[order[b]]
	})

	route := make([]int, 0, o.n)
	var dropped []int
	for _, node := range order {
		if r, ok := o.bestInsertion(route, node); ok {
			route = r
		} else {
			dropped = append(dropped, node)
		}
	}
	return route, dropped
}

func (o *optimizer) bestInsertion(route []int, node int) ([]int, bool) {
	best := math.Inf(1)
	bestPos := -1
	candidate := make([]int, len(route)+1)
	for pos := 0; pos <= len(route); pos++ {
		copy(candidate, route[:pos])
		candidate[pos] = node
		copy(candidate[pos+1:], route[pos:])
		if e := o.eval(candidate); e.feasible && e.cost < best {
			best, bestPos = e.cost, pos
		}
	}
	if bestPos < 0 {
		return route, false
	}
	out := make([]int, 0, len(route)+1)
	out = append(out, route[:bestPos]...)
	out = append(out, node)
	out = append(out, route[bestPos:]...)
	return out, true
}

// improve applies 2-opt segment reversal and single-stop relocation until no move helps.
func (o *optimizer) improve(ctx context.Context, route []int) []int {
	if len(route) < 3 {
		return route
	}
	current := o.eval(route).cost
	work := make([]int, len(route))
	for round := 0; round < maxImprovementRounds; round++ {
		if ctx.Err() != nil {
			break
		}
		improved := false

		// 2-opt: reverse route[i..k].
		for i := 0; i < len(route)-1; i++ {
			for k := i + 1; k < len(route); k++ {
				copy(work, route)
				reverse(work[i : k+1])
				if e := o.eval(work); e.feasible && e.cost < current-improvementEpsilon {
					copy(route, work)
					current = e.cost
					improved = true
				}
			}
		}

		// Relocate: move one stop to a different position.
		for i := 0; i < len(route); i++ {
			for j := 0; j < len(route); j++ {
				if i == j {
					continue
				}
				relocate(work, route, i, j)
				if e := o.eval(work); e.feasible && e.cost < current-improvementEpsilon {
					copy(route, work)
					current = e.cost
					improved = true
				}
			}
		}

		if !improved {
			break
		}
	}
	return route
}

// reinsert retries dropped stops, highest priority first, after improvement freed time.
func (o *optimizer) reinsert(route, dropped []int) ([]int, []int) {
	sort.SliceStable(dropped, func(a, b int) bool { return o.priority[dropped[a]] > o.priority[dropped[b]] })
	var still []int
	for _, node := range dropped {
		if r, ok := o.bestInsertion(route, node); ok {
			route = r
		} else {
			still = append(still, node)
		}
	}
	return route, still
}

func (o *optimizer) toPlan(route, dropped []int) Plan {
	plan := Plan{Stops: make([]PlannedStop, 0, len(route)), Dropped: make([]Dropped, 0, len(dropped)), Algorithm: algorithmName}
	var t, km float64
	prev := 0
	for i, node := range route {
		leg := o.km[prev][node]
		km += leg
		t += leg * o.minPerKm
		arrive := o.req.StartAt.Add(minutes(t))
		late := t > o.dueMin[node]
		t += o.service[node]
		plan.Stops = append(plan.Stops, PlannedStop{
			ID:       o.req.Stops[node-1].ID,
			Sequence: i + 1,
			ArriveAt: arrive,
			DepartAt: o.req.StartAt.Add(minutes(t)),
			LegKm:    round(leg, 3),
			Late:     late,
		})
		if late {
			plan.LateCount++
		}
		prev = node
	}
	if o.req.ReturnToDepot && len(route) > 0 {
		leg := o.km[prev][0]
		km += leg
		t += leg * o.minPerKm
	}
	for _, node := range dropped {
		plan.Dropped = append(plan.Dropped, Dropped{ID: o.req.Stops[node-1].ID, Reason: reasonExceedsShift})
	}
	plan.TotalKm = round(km, 3)
	plan.TotalMinutes = round(t, 1)
	return plan
}

func reverse(s []int) {
	for i, j := 0, len(s)-1; i < j; i, j = i+1, j-1 {
		s[i], s[j] = s[j], s[i]
	}
}

// relocate writes into dst the route src with element i moved to index j.
func relocate(dst, src []int, i, j int) {
	v := src[i]
	k := 0
	for idx, x := range src {
		if idx == i {
			continue
		}
		if k == j {
			dst[k] = v
			k++
		}
		dst[k] = x
		k++
	}
	if k == j {
		dst[k] = v
	}
}

func minutes(m float64) time.Duration { return time.Duration(m * float64(time.Minute)) }

func round(v float64, places int) float64 {
	p := math.Pow(10, float64(places))
	return math.Round(v*p) / p
}
