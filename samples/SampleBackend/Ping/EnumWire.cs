using System.Text.Json.Serialization;

namespace SampleBackend.Ping;

/// <summary>A delivery option. <c>PickUp</c> carries an explicit wire name.</summary>
public enum Shipping
{
    Standard,
    NextDay,
    [JsonStringEnumMemberName("pick-up")] PickUp,
}

/// <summary>
/// One enum, four wire forms (ADR 0023). The backend registers a camelCase string-enum converter in
/// its options, so <c>Default</c> is <c>"nextDay"</c>; a property-level converter beats the options
/// (<c>AsWritten</c> is <c>"NextDay"</c>, <c>AsNumber</c> is <c>1</c>); and an explicit member name
/// beats the naming policy (<c>Named</c> is <c>"pick-up"</c>).
/// </summary>
public sealed record EnumWire(
    Shipping Default,
    [property: JsonConverter(typeof(JsonStringEnumConverter<Shipping>))] Shipping AsWritten,
    [property: JsonConverter(typeof(JsonNumberEnumConverter<Shipping>))] Shipping AsNumber,
    Shipping Named);
