// Package geo holds small geodesy helpers shared by the routing and clustering code.
package geo

import "math"

const earthRadiusMeters = 6_371_008.8

// Point is a WGS84 coordinate.
type Point struct {
	Lat float64 `json:"lat"`
	Lon float64 `json:"lon"`
}

// Valid reports whether the coordinate is within WGS84 bounds.
func (p Point) Valid() bool {
	return p.Lat >= -90 && p.Lat <= 90 && p.Lon >= -180 && p.Lon <= 180 &&
		!math.IsNaN(p.Lat) && !math.IsNaN(p.Lon)
}

// HaversineMeters returns the great-circle distance between two points in meters.
func HaversineMeters(a, b Point) float64 {
	dLat := rad(b.Lat - a.Lat)
	dLon := rad(b.Lon - a.Lon)
	h := math.Sin(dLat/2)*math.Sin(dLat/2) +
		math.Cos(rad(a.Lat))*math.Cos(rad(b.Lat))*math.Sin(dLon/2)*math.Sin(dLon/2)
	return 2 * earthRadiusMeters * math.Asin(math.Min(1, math.Sqrt(h)))
}

// MetersPerDegree returns the approximate meters per degree of latitude and longitude at lat.
func MetersPerDegree(lat float64) (latM, lonM float64) {
	latM = 111_320.0
	lonM = 111_320.0 * math.Max(0.01, math.Cos(rad(lat)))
	return
}

func rad(d float64) float64 { return d * math.Pi / 180 }
