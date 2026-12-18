package geo

import (
	"math"
	"testing"
)

func TestHaversineKnownDistance(t *testing.T) {
	// One degree of latitude is ~111.2 km.
	d := HaversineMeters(Point{40, -105}, Point{41, -105})
	if math.Abs(d-111_195) > 200 {
		t.Fatalf("expected ~111195m, got %.0f", d)
	}
}

func TestHaversineZero(t *testing.T) {
	p := Point{40.01, -105.27}
	if d := HaversineMeters(p, p); d != 0 {
		t.Fatalf("expected 0, got %f", d)
	}
}

func TestValid(t *testing.T) {
	cases := []struct {
		p    Point
		want bool
	}{
		{Point{0, 0}, true},
		{Point{90, 180}, true},
		{Point{91, 0}, false},
		{Point{0, -181}, false},
		{Point{math.NaN(), 0}, false},
	}
	for _, c := range cases {
		if got := c.p.Valid(); got != c.want {
			t.Errorf("%v.Valid() = %v, want %v", c.p, got, c.want)
		}
	}
}
