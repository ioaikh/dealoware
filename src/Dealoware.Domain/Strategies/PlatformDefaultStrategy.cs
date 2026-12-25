using Dealoware.Domain.Negotiations;

namespace Dealoware.Domain.Strategies;

/// <summary>
/// T63 (E5.9, A8, PRD decision 128, task document 2.5, 3.6): one of the platform's default
/// strategies, kept by the operator in the admin console. It belongs to no participant. It holds
/// a name and a guidance (<see cref="StrategyBody"/>, field class <c>PlatformDefaultGuidance</c>)
/// sized as an original's, the fixed guardrails (<see cref="MaxRounds"/>,
/// <see cref="AcceptedTermsJson"/>, <see cref="StricterAfterDeal"/>) and the end time as a
/// duration (<see cref="EndsAfterMinutes"/>, never "no limit"); <b>no price, no currency and no
/// accept flag</b>: a copy made from it holds its prices not set and its accepts always wait.
/// <para>
/// One row in use for each type (<see cref="NegotiationTypes"/>), always: a unique index filtered
/// on <see cref="InUse"/> true and <see cref="DeletedAt"/> null. A row's type is fixed at its
/// create. The delete is soft. The five built-ins (<see cref="IsBuiltIn"/>,
/// <see cref="PlatformDefaultBuiltIns"/>) are seeded, never inserted by the migration. T63a adds
/// the table and this entity; T63c the seed (<see cref="FromBuiltIn"/>) and the console's writes
/// (<see cref="Create"/>, <see cref="Change"/>, <see cref="SoftDelete"/>);
/// T63f the copies made from a row.
/// </para>
/// </summary>
public sealed class PlatformDefaultStrategy
{
    public const string TableName = "PlatformDefaultStrategies";

    /// <summary>The database's check that the type is one of the five codes.</summary>
    public const string NegotiationTypeCheck = "CK_PlatformDefaultStrategies_NegotiationType";

    /// <summary>The check's text, valid on both databases (<see cref="NegotiationTypes.All"/>).</summary>
    public const string NegotiationTypeCheckSql = "\"NegotiationType\" IN ('sale', 'rental', 'service', 'exchange', 'other')";

    /// <summary>The database's check that the end time is 1 to 525,600 minutes: a platform default always ends.</summary>
    public const string EndsAfterMinutesCheck = "CK_PlatformDefaultStrategies_EndsAfterMinutes";

    /// <summary>The check's text, valid on both databases.</summary>
    public const string EndsAfterMinutesCheckSql = "\"EndsAfterMinutes\" >= 1 AND \"EndsAfterMinutes\" <= 525600";

    /// <summary>The most rows not deleted (task document 2.5), as the cap of a participant's originals.</summary>
    public const int MaxLive = StrategyRules.MaxPerParticipant;

    public Guid Id { get; private set; }

    /// <summary>One of <see cref="NegotiationTypes.All"/>; fixed at the row's create.</summary>
    public string NegotiationType { get; private set; } = string.Empty;

    public string? Name { get; private set; }

    /// <summary>The guidance, read by the operator alone (field class <c>PlatformDefaultGuidance</c>).</summary>
    public string? StrategyBody { get; private set; }

    public int? MaxRounds { get; private set; }

    /// <summary>The accepted terms as stored, a JSON array of strings, as on an original; null means none.</summary>
    public string? AcceptedTermsJson { get; private set; }

    public bool StricterAfterDeal { get; private set; }

    /// <summary>The end time as a duration in whole minutes, 1 to 525,600; never "no limit".</summary>
    public int EndsAfterMinutes { get; private set; }

    /// <summary>True for the one row of its type that copies are made from.</summary>
    public bool InUse { get; private set; }

    /// <summary>True for the five rows seeded from <see cref="PlatformDefaultBuiltIns"/>.</summary>
    public bool IsBuiltIn { get; private set; }

    /// <summary>The engine's concurrency version; every change and every in-use choice moves it.</summary>
    public uint Version { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>Set by the console's soft delete; a deleted row is kept.</summary>
    public DateTimeOffset? DeletedAt { get; private set; }

    private PlatformDefaultStrategy() { }

    /// <summary>
    /// T63c (task document 2.5): a built-in as the seed stores it: its fixed ID, type, name and
    /// guidance, the fixed guardrails of <see cref="PlatformDefaultBuiltIns"/>, in use, built in,
    /// version 0.
    /// </summary>
    public static PlatformDefaultStrategy FromBuiltIn(PlatformDefaultBuiltIn builtIn, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(builtIn);
        var at = now.ToUniversalTime();
        return new PlatformDefaultStrategy
        {
            Id = builtIn.Id,
            NegotiationType = builtIn.NegotiationType,
            Name = builtIn.Name,
            StrategyBody = builtIn.StrategyBody,
            MaxRounds = PlatformDefaultBuiltIns.MaxRounds,
            AcceptedTermsJson = PlatformDefaultBuiltIns.AcceptedTermsJson,
            StricterAfterDeal = PlatformDefaultBuiltIns.StricterAfterDeal,
            EndsAfterMinutes = PlatformDefaultBuiltIns.EndsAfterMinutes,
            InUse = true,
            IsBuiltIn = true,
            Version = PlatformDefaultBuiltIns.Version,
            CreatedAt = at,
            UpdatedAt = at
        };
    }

    /// <summary>
    /// T63c (task document 2.5, 3.1): the operator's create, from values the console checked
    /// (<see cref="PlatformDefaultRules"/>): not in use, not built in, version 0. Its type is
    /// fixed from here on.
    /// </summary>
    public static PlatformDefaultStrategy Create(
        Guid id,
        string negotiationType,
        string? name,
        string? strategyBody,
        int? maxRounds,
        string? acceptedTermsJson,
        bool stricterAfterDeal,
        int endsAfterMinutes,
        DateTimeOffset now)
    {
        if (!NegotiationTypes.All.Contains(negotiationType, StringComparer.Ordinal))
            throw new ArgumentException("Not a type of negotiation.", nameof(negotiationType));
        var at = now.ToUniversalTime();
        return new PlatformDefaultStrategy
        {
            Id = id,
            NegotiationType = negotiationType,
            Name = name,
            StrategyBody = strategyBody,
            MaxRounds = maxRounds,
            AcceptedTermsJson = acceptedTermsJson,
            StricterAfterDeal = stricterAfterDeal,
            EndsAfterMinutes = endsAfterMinutes,
            InUse = false,
            IsBuiltIn = false,
            Version = 0,
            CreatedAt = at,
            UpdatedAt = at
        };
    }

    /// <summary>
    /// T63c (task document 2.5, 3.1): the operator's change, from values the console checked: the
    /// text and the fixed guardrails as they now are, and, with <paramref name="chooseInUse"/>, this
    /// row chosen as the one in use for its type (the row it replaces is cleared first, in the same
    /// transaction; the filtered unique index is the last word). A row in use stays in use: only
    /// choosing another clears it. Moves <see cref="Version"/> once and <see cref="UpdatedAt"/>.
    /// </summary>
    public void Change(
        string? name,
        string? strategyBody,
        int? maxRounds,
        string? acceptedTermsJson,
        bool stricterAfterDeal,
        int endsAfterMinutes,
        bool chooseInUse,
        DateTimeOffset now)
    {
        Name = name;
        StrategyBody = strategyBody;
        MaxRounds = maxRounds;
        AcceptedTermsJson = acceptedTermsJson;
        StricterAfterDeal = stricterAfterDeal;
        EndsAfterMinutes = endsAfterMinutes;
        InUse = InUse || chooseInUse;
        Touch(now);
    }

    /// <summary>
    /// T63c (task document 2.5): the console's soft delete. False when the row is deleted already;
    /// the row in use is never deleted (the console refuses it first). Moves <see cref="Version"/>
    /// and <see cref="UpdatedAt"/>.
    /// </summary>
    public bool SoftDelete(DateTimeOffset now)
    {
        if (DeletedAt is not null || InUse)
            return false;
        DeletedAt = now.ToUniversalTime();
        Touch(now);
        return true;
    }

    private void Touch(DateTimeOffset now)
    {
        Version++;
        UpdatedAt = now.ToUniversalTime();
    }
}
