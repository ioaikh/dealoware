namespace Dealoware.Api.Tests;

/// <summary>
/// A unique test id made of letters only. Offer terms refuse a run of ten or more digits as a
/// phone number (T15, OfferTerms), and about one GUID in twelve holds such a run, so terms built
/// from a raw GUID were refused at random. Each digit of the GUID is read as a letter g to p.
/// </summary>
internal static class TestIds
{
    public static string Letters() => Letters(32);

    public static string Letters(int length)
    {
        var hex = Guid.NewGuid().ToString("N")[..length];
        return string.Create(hex.Length, hex, static (span, source) =>
        {
            for (var i = 0; i < source.Length; i++)
                span[i] = char.IsAsciiDigit(source[i]) ? (char)('g' + (source[i] - '0')) : source[i];
        });
    }
}
