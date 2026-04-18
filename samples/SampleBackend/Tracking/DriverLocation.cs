namespace SampleBackend.Tracking;

public sealed record DriverLocation(double Lat, double Lng, DateTimeOffset RecordedAt);
