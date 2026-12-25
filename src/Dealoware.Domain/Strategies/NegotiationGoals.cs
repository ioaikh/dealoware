namespace Dealoware.Domain.Strategies;

/// <summary>
/// T63 (task document 2.7): the person's negotiation goal, picked from a fixed list. Kept on the
/// profile as the usual goal (<see cref="ParticipantDefaultChoices.Goal"/>) and for each side of a
/// negotiation (<see cref="NegotiationSideGoal"/>); <see cref="FairValue"/> when never picked.
/// Strategy data, read by its owner only (field class <c>StrategyDefaults</c>). It steers nothing
/// in T63. T63a gives the seven stored codes, which the database checks on the profile's row; the
/// routes that read and write them come with T63b.
/// </summary>
public static class NegotiationGoals
{
    /// <summary>"The best price for me".</summary>
    public const string MaxValue = "max-value";

    /// <summary>"A fair price": the goal of a person who never picked one.</summary>
    public const string FairValue = "fair-value";

    /// <summary>"A deal within a set time".</summary>
    public const string LimitedTime = "limited-time";

    /// <summary>"No hurry".</summary>
    public const string UnlimitedTime = "unlimited-time";

    /// <summary>"As fast as possible".</summary>
    public const string Express = "express";

    /// <summary>"Only a few offers".</summary>
    public const string FewOffers = "few-offers";

    /// <summary>"The most extras".</summary>
    public const string MaxBenefits = "max-benefits";

    /// <summary>The goal read where none was picked (task document 2.7).</summary>
    public const string Default = FairValue;

    /// <summary>The longest code stored (task document 3.6: at most 32 characters).</summary>
    public const int CodeMax = 32;

    /// <summary>The seven codes, in the order of task document 2.7.</summary>
    public static readonly IReadOnlyList<string> All = [MaxValue, FairValue, LimitedTime, UnlimitedTime, Express, FewOffers, MaxBenefits];
}
