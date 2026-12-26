using System.Globalization;

namespace Dealoware.Domain.Settings;

/// <summary>
/// T61 (E1.8, E3.12, A6, task document 2.2, 2.4, 3.1): the five settings of the field checks, each
/// a row of the engine settings table with a key and a row ID fixed in the code (T10's rule). None
/// is seeded: a missing row means the default.
/// <list type="bullet">
/// <item>The contact check of offer terms, and that of listings and of a start's intent: on or off,
/// default on. Only the exact text <see cref="Off"/> is off, so no fault ever turns one off.</item>
/// <item>The two outside services, Jev and the AI model: on or off, default off. Only the exact
/// text <see cref="On"/> is on, so no fault ever sends a text anywhere.</item>
/// <item>The calls each outside service may be asked in one UTC day: 0 to 100,000, default 1,000.</item>
/// </list>
/// They are read once in each checked write, so a change acts on the next one.
/// </summary>
public static class FieldCheckSetting
{
    /// <summary>The contact check of offer terms and of a strategy's accepted terms.</summary>
    public const string OfferTermsContactCheckKey = "offer-terms-contact-check";

    /// <summary>The contact check of a listing's texts and of a start's intent.</summary>
    public const string ListingContactCheckKey = "listing-contact-check";

    /// <summary>Whether TypeSafe AI's Jev may be asked.</summary>
    public const string JevKey = "field-check-jev";

    /// <summary>Whether Anthropic's AI model may be asked.</summary>
    public const string ModelKey = "field-check-model";

    /// <summary>The calls a day for each outside service.</summary>
    public const string DailyCallsKey = "field-check-daily-calls";

    public const string On = "on";
    public const string Off = "off";

    public const int DailyCallsDefault = 1_000;
    public const int DailyCallsMin = 0;
    public const int DailyCallsMax = 100_000;

    /// <summary>The five keys, in the order the engine settings page shows them.</summary>
    public static readonly IReadOnlyList<string> Keys =
        [OfferTermsContactCheckKey, ListingContactCheckKey, JevKey, ModelKey, DailyCallsKey];

    /// <summary>The four a checked listing write or start reads: all but the offers' switch.</summary>
    public static readonly IReadOnlyList<string> ListingKeys = [ListingContactCheckKey, JevKey, ModelKey, DailyCallsKey];

    /// <summary>Each setting's row ID, the same in every database.</summary>
    public static readonly IReadOnlyDictionary<string, Guid> RowIds = new Dictionary<string, Guid>(StringComparer.Ordinal)
    {
        [OfferTermsContactCheckKey] = new("5e1d0c7a-4b2e-4f10-9a3d-7c1e0d101500"),
        [ListingContactCheckKey] = new("5e1d0c7a-4b2e-4f10-9a3d-7c1e0d101600"),
        [JevKey] = new("5e1d0c7a-4b2e-4f10-9a3d-7c1e0d101700"),
        [ModelKey] = new("5e1d0c7a-4b2e-4f10-9a3d-7c1e0d101800"),
        [DailyCallsKey] = new("5e1d0c7a-4b2e-4f10-9a3d-7c1e0d101900"),
    };

    /// <summary>One of the two contact checks: on unless the row holds exactly <see cref="Off"/>.</summary>
    public static bool IsContactCheckKey(string key) => key is OfferTermsContactCheckKey or ListingContactCheckKey;

    /// <summary>One of the two outside services: off unless the row holds exactly <see cref="On"/>.</summary>
    public static bool IsServiceKey(string key) => key is JevKey or ModelKey;

    /// <summary>Whether the stored value of a contact check has it on; a missing row (null) has.</summary>
    public static bool ContactCheckFrom(string? value) => !string.Equals(value, Off, StringComparison.Ordinal);

    /// <summary>Whether the stored value of an outside service has it on; a missing row (null) has not.</summary>
    public static bool ServiceFrom(string? value) => string.Equals(value, On, StringComparison.Ordinal);

    /// <summary>The daily cap a stored value gives, or null when it is not one (plain digits, 0 to 100,000).</summary>
    public static int? ParseDailyCalls(string? value)
        => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var calls) && calls <= DailyCallsMax
            ? calls
            : null;

    /// <summary>The daily cap a stored value gives; the default with no row or a bad one.</summary>
    public static int DailyCallsFrom(string? value) => ParseDailyCalls(value) ?? DailyCallsDefault;

    /// <summary>Whether a value is one the setting <paramref name="key"/> allows.</summary>
    public static bool IsValue(string key, string? value) => key == DailyCallsKey
        ? ParseDailyCalls(value) is not null
        : value is On or Off;
}
