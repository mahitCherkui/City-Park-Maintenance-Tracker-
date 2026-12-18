// Package hotspot finds spatial clusters of recurring park issues using DBSCAN with a
// uniform grid index, so supervisors can target chronic problem areas for capital repairs.
package hotspot

import (
	"errors"
	"math"
	"sort"

	"github.com/mahitCherkui/City-Park-Maintenance-Tracker-/services/dispatcher/internal/geo"
)

// MaxPoints bounds a single request.
const MaxPoints = 20_000

// Point is a weighted observation (e.g. a report weighted by priority and corroboration).
type Point struct {
	ID     string  `json:"id"`
	Lat    float64 `json:"lat"`
	Lon    float64 `json:"lon"`
	Weight float64 `json:"weight"`
}

// Request configures clustering.
type Request struct {
	EpsMeters float64 `json:"eps_meters"`
	MinPoints int     `json:"min_points"`
	Points    []Point `json:"points"`
}

// Cluster is a detected hotspot.
type Cluster struct {
	ClusterID    int       `json:"cluster_id"`
	Center       geo.Point `json:"center"`
	RadiusMeters float64   `json:"radius_meters"`
	Count        int       `json:"count"`
	TotalWeight  float64   `json:"total_weight"`
	MemberIDs    []string  `json:"member_ids"`
}

// Response lists hotspots ordered by total weight, heaviest first.
type Response struct {
	Hotspots   []Cluster `json:"hotspots"`
	NoiseCount int       `json:"noise_count"`
}

// ErrInvalid wraps request validation failures.
var ErrInvalid = errors.New("invalid hotspot request")

const (
	unvisited = 0
	noise     = -1
)

type cell struct{ x, y int }

// Find runs DBSCAN over the request's points.
func Find(req Request) (Response, error) {
	if req.EpsMeters <= 0 || req.EpsMeters > 10_000 {
		return Response{}, errors.Join(ErrInvalid, errors.New("eps_meters must be in (0, 10000]"))
	}
	if req.MinPoints < 1 {
		return Response{}, errors.Join(ErrInvalid, errors.New("min_points must be >= 1"))
	}
	if len(req.Points) > MaxPoints {
		return Response{}, errors.Join(ErrInvalid, errors.New("too many points"))
	}
	for _, p := range req.Points {
		if !(geo.Point{Lat: p.Lat, Lon: p.Lon}).Valid() {
			return Response{}, errors.Join(ErrInvalid, errors.New("point "+p.ID+" has invalid coordinates"))
		}
	}
	pts := req.Points
	if len(pts) == 0 {
		return Response{Hotspots: []Cluster{}}, nil
	}

	// Grid with eps-sized cells: all neighbours of a point lie in its 3x3 block of cells.
	var meanLat float64
	for _, p := range pts {
		meanLat += p.Lat
	}
	meanLat /= float64(len(pts))
	latM, lonM := geo.MetersPerDegree(meanLat)
	cellLat, cellLon := req.EpsMeters/latM, req.EpsMeters/lonM
	cellOf := func(p Point) cell {
		return cell{int(math.Floor(p.Lon / cellLon)), int(math.Floor(p.Lat / cellLat))}
	}
	grid := make(map[cell][]int, len(pts))
	for i, p := range pts {
		c := cellOf(p)
		grid[c] = append(grid[c], i)
	}

	neighbours := func(i int) []int {
		c := cellOf(pts[i])
		pi := geo.Point{Lat: pts[i].Lat, Lon: pts[i].Lon}
		var out []int
		for dx := -1; dx <= 1; dx++ {
			for dy := -1; dy <= 1; dy++ {
				for _, j := range grid[cell{c.x + dx, c.y + dy}] {
					if geo.HaversineMeters(pi, geo.Point{Lat: pts[j].Lat, Lon: pts[j].Lon}) <= req.EpsMeters {
						out = append(out, j)
					}
				}
			}
		}
		return out
	}

	labels := make([]int, len(pts))
	clusterID := 0
	for i := range pts {
		if labels[i] != unvisited {
			continue
		}
		nb := neighbours(i)
		if len(nb) < req.MinPoints {
			labels[i] = noise
			continue
		}
		clusterID++
		labels[i] = clusterID
		queue := append([]int(nil), nb...)
		for q := 0; q < len(queue); q++ {
			j := queue[q]
			if labels[j] == noise {
				labels[j] = clusterID // border point
			}
			if labels[j] != unvisited {
				continue
			}
			labels[j] = clusterID
			if nbj := neighbours(j); len(nbj) >= req.MinPoints {
				queue = append(queue, nbj...)
			}
		}
	}

	return summarise(pts, labels, clusterID), nil
}

func summarise(pts []Point, labels []int, n int) Response {
	members := make([][]int, n+1)
	noiseCount := 0
	for i, l := range labels {
		if l == noise {
			noiseCount++
			continue
		}
		members[l] = append(members[l], i)
	}

	out := Response{Hotspots: make([]Cluster, 0, n), NoiseCount: noiseCount}
	for id := 1; id <= n; id++ {
		idx := members[id]
		if len(idx) == 0 {
			continue
		}
		var wSum, lat, lon float64
		for _, i := range idx {
			w := math.Max(pts[i].Weight, 1e-9)
			wSum += w
			lat += pts[i].Lat * w
			lon += pts[i].Lon * w
		}
		center := geo.Point{Lat: lat / wSum, Lon: lon / wSum}
		var radius float64
		ids := make([]string, 0, len(idx))
		for _, i := range idx {
			radius = math.Max(radius, geo.HaversineMeters(center, geo.Point{Lat: pts[i].Lat, Lon: pts[i].Lon}))
			ids = append(ids, pts[i].ID)
		}
		sort.Strings(ids)
		var total float64
		for _, i := range idx {
			total += pts[i].Weight
		}
		out.Hotspots = append(out.Hotspots, Cluster{
			Center:       geo.Point{Lat: round(center.Lat, 6), Lon: round(center.Lon, 6)},
			RadiusMeters: round(radius, 1),
			Count:        len(idx),
			TotalWeight:  round(total, 2),
			MemberIDs:    ids,
		})
	}
	sort.SliceStable(out.Hotspots, func(a, b int) bool {
		return out.Hotspots[a].TotalWeight > out.Hotspots[b].TotalWeight
	})
	for i := range out.Hotspots {
		out.Hotspots[i].ClusterID = i + 1
	}
	return out
}

func round(v float64, places int) float64 {
	p := math.Pow(10, float64(places))
	return math.Round(v*p) / p
}
