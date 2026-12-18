package hotspot

import (
	"errors"
	"fmt"
	"math/rand"
	"testing"
)

func blob(prefix string, lat, lon float64, n int, spreadDeg float64, rng *rand.Rand) []Point {
	out := make([]Point, n)
	for i := range out {
		out[i] = Point{
			ID:     fmt.Sprintf("%s-%d", prefix, i),
			Lat:    lat + (rng.Float64()-0.5)*spreadDeg,
			Lon:    lon + (rng.Float64()-0.5)*spreadDeg,
			Weight: 1,
		}
	}
	return out
}

func TestFindsTwoClustersAndNoise(t *testing.T) {
	rng := rand.New(rand.NewSource(3))
	pts := append(blob("a", 40.0100, -105.2700, 12, 0.0005, rng), blob("b", 40.0300, -105.2900, 6, 0.0005, rng)...)
	// Isolated outliers.
	pts = append(pts, Point{ID: "x", Lat: 40.05, Lon: -105.20, Weight: 1}, Point{ID: "y", Lat: 39.98, Lon: -105.35, Weight: 1})

	res, err := Find(Request{EpsMeters: 100, MinPoints: 3, Points: pts})
	if err != nil {
		t.Fatal(err)
	}
	if len(res.Hotspots) != 2 {
		t.Fatalf("expected 2 hotspots, got %d: %+v", len(res.Hotspots), res.Hotspots)
	}
	if res.NoiseCount != 2 {
		t.Fatalf("expected 2 noise points, got %d", res.NoiseCount)
	}
	if res.Hotspots[0].Count != 12 || res.Hotspots[0].ClusterID != 1 {
		t.Fatalf("heaviest cluster should be first with 12 members, got %+v", res.Hotspots[0])
	}
	if res.Hotspots[0].RadiusMeters > 100 {
		t.Fatalf("radius unexpectedly large: %.1f", res.Hotspots[0].RadiusMeters)
	}
}

func TestWeightsOrderClusters(t *testing.T) {
	rng := rand.New(rand.NewSource(9))
	small := blob("small", 40.0100, -105.2700, 3, 0.0003, rng)
	for i := range small {
		small[i].Weight = 50 // few but severe
	}
	big := blob("big", 40.0300, -105.2900, 8, 0.0003, rng)

	res, err := Find(Request{EpsMeters: 80, MinPoints: 3, Points: append(big, small...)})
	if err != nil {
		t.Fatal(err)
	}
	if res.Hotspots[0].MemberIDs[0][:5] != "small" {
		t.Fatalf("expected severe cluster first, got %+v", res.Hotspots[0])
	}
}

func TestEmptyInput(t *testing.T) {
	res, err := Find(Request{EpsMeters: 50, MinPoints: 2})
	if err != nil || len(res.Hotspots) != 0 {
		t.Fatalf("unexpected: %+v %v", res, err)
	}
}

func TestInvalidRequests(t *testing.T) {
	for _, req := range []Request{
		{EpsMeters: 0, MinPoints: 2},
		{EpsMeters: 50, MinPoints: 0},
		{EpsMeters: 50, MinPoints: 2, Points: []Point{{ID: "bad", Lat: 200}}},
	} {
		if _, err := Find(req); !errors.Is(err, ErrInvalid) {
			t.Fatalf("expected ErrInvalid for %+v, got %v", req, err)
		}
	}
}

func BenchmarkFind10k(b *testing.B) {
	rng := rand.New(rand.NewSource(1))
	var pts []Point
	for c := 0; c < 50; c++ {
		pts = append(pts, blob(fmt.Sprint(c), 40+rng.Float64()*0.1, -105.3+rng.Float64()*0.1, 200, 0.002, rng)...)
	}
	b.ResetTimer()
	for i := 0; i < b.N; i++ {
		if _, err := Find(Request{EpsMeters: 60, MinPoints: 4, Points: pts}); err != nil {
			b.Fatal(err)
		}
	}
}
