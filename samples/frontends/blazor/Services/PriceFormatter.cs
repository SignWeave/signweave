namespace SampleBackend.Blazor.Services;

internal static class PriceFormatter
{
    public static string Format(int cents)
    {
        var euros = cents / 100;
        var centsPart = (cents % 100).ToString().PadLeft(2, '0');
        return $"€{euros}.{centsPart}";
    }
}
