using ZiApp.Domain.Instruments;

namespace ZiApp.IntegrationTests;

internal static class TestIsin
{
    /// <summary>A random, invented ISIN with a correct check digit.</summary>
    public static string Create()
    {
        string body = "US" + Guid.CreateVersion7().ToString("N")[^9..].ToUpperInvariant();
        return Enumerable.Range(0, 10).Select(digit => $"{body}{digit}").Single(Instrument.IsIsinValid);
    }
}
