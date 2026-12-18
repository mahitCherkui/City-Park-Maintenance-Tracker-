// Package routing plans a single crew's work day: which assigned jobs to visit and in
// what order, subject to a shift length, while favouring high-priority and SLA-critical work.
package routing

import (
	"errors"
	"fmt"
	"time"

	"github.com/mahitCherkui/City-Park-Maintenance-Tracker-/services/dispatcher/internal/geo"
)

// MaxStops bounds the problem size so a single request cannot monopolise the CPU.
const MaxStops = 300

// Stop is a job to visit.
type Stop struct {
	ID             string     `json:"id"`
	Lat            float64    `json:"lat"`
	Lon            float64    `json:"lon"`
	Priority       int        `json:"priority"`
	ServiceMinutes float64    `json:"service_minutes"`
	DueAt          *time.Time `json:"due_at,omitempty"`
}

// Request describes the routing problem for one crew.
type Request struct {
	Depot         geo.Point `json:"depot"`
	StartAt       time.Time `json:"start_at"`
	ShiftMinutes  float64   `json:"shift_minutes"`
	SpeedKmh      float64   `json:"speed_kmh"`
	ReturnToDepot bool      `json:"return_to_depot"`
	Stops         []Stop    `json:"stops"`
}

// PlannedStop is a stop placed on the route with its schedule.
type PlannedStop struct {
	ID       string    `json:"id"`
	Sequence int       `json:"sequence"`
	ArriveAt time.Time `json:"arrive_at"`
	DepartAt time.Time `json:"depart_at"`
	LegKm    float64   `json:"leg_km"`
	Late     bool      `json:"late"`
}

// Dropped is a stop that could not fit in the shift.
type Dropped struct {
	ID     string `json:"id"`
	Reason string `json:"reason"`
}

// Plan is the optimizer's answer.
type Plan struct {
	Stops        []PlannedStop `json:"stops"`
	Dropped      []Dropped     `json:"dropped"`
	TotalKm      float64       `json:"total_km"`
	TotalMinutes float64       `json:"total_minutes"`
	LateCount    int           `json:"late_count"`
	Algorithm    string        `json:"algorithm"`
}

// ValidationError is returned for malformed requests and maps to HTTP 422.
type ValidationError struct{ Msg string }

func (e *ValidationError) Error() string { return e.Msg }

func invalid(format string, a ...any) error { return &ValidationError{Msg: fmt.Sprintf(format, a...)} }

// IsValidation reports whether err is a request validation failure.
func IsValidation(err error) bool {
	var v *ValidationError
	return errors.As(err, &v)
}

// Validate checks request bounds and applies defaults.
func (r *Request) Validate() error {
	if !r.Depot.Valid() {
		return invalid("depot coordinates are out of range")
	}
	if r.StartAt.IsZero() {
		return invalid("start_at is required")
	}
	if r.ShiftMinutes <= 0 || r.ShiftMinutes > 24*60 {
		return invalid("shift_minutes must be in (0, 1440]")
	}
	if r.SpeedKmh == 0 {
		r.SpeedKmh = 25
	}
	if r.SpeedKmh < 1 || r.SpeedKmh > 130 {
		return invalid("speed_kmh must be between 1 and 130")
	}
	if len(r.Stops) > MaxStops {
		return invalid("at most %d stops per request (got %d)", MaxStops, len(r.Stops))
	}
	seen := make(map[string]struct{}, len(r.Stops))
	for i, s := range r.Stops {
		if s.ID == "" {
			return invalid("stops[%d].id is required", i)
		}
		if _, dup := seen[s.ID]; dup {
			return invalid("duplicate stop id %q", s.ID)
		}
		seen[s.ID] = struct{}{}
		if !(geo.Point{Lat: s.Lat, Lon: s.Lon}).Valid() {
			return invalid("stops[%d] coordinates are out of range", i)
		}
		if s.Priority < 0 || s.Priority > 100 {
			return invalid("stops[%d].priority must be 0-100", i)
		}
		if s.ServiceMinutes < 0 || s.ServiceMinutes > 12*60 {
			return invalid("stops[%d].service_minutes must be 0-720", i)
		}
	}
	return nil
}
