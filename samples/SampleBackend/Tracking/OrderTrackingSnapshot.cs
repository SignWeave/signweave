namespace SampleBackend.Tracking;

public sealed record OrderTrackingSnapshot(
    System.Guid OrderId,
    Orders.OrderStatus Status,
    System.DateTimeOffset PlacedAt,
    System.DateTimeOffset? EstimatedDeliveryAt,
    DriverPosition? Driver);

public sealed record DriverPosition(
    double Latitude,
    double Longitude,
    double HeadingDegrees,
    double SpeedKmh,
    System.DateTimeOffset CapturedAt);
