namespace ParkOps.Api.Domain;

public readonly record struct GeoPoint(double Latitude, double Longitude)
{
    public bool IsValid =>
        Latitude is >= -90 and <= 90 &&
        Longitude is >= -180 and <= 180 &&
        !double.IsNaN(Latitude) && !double.IsNaN(Longitude);
}
