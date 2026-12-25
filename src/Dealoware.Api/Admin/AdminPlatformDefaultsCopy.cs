using System.Globalization;
using Dealoware.Domain.Negotiations;

namespace Dealoware.Api.Admin;

/// <summary>
/// T63c (A8, task document 2.5): the words of screen S-E2 "Default strategies". No document gives
/// them, so every sentence here is new copy, kept in one place to be replaced. The rule sentences
/// the API answers with are <see cref="Dealoware.Domain.Strategies.PlatformDefaultRules"/>'s and the
/// strategies' own (T21); the 409 of a stale change is the console's (<see cref="AdminEditCopy.Conflict"/>).
/// </summary>
public static class AdminPlatformDefaultsCopy
{
    public const string Lede =
        "The strategy a side of a negotiation gets when it has none of its own: one in use for each type of negotiation. "
        + "A change reaches only the copies made after it. Every assistant on a copy made from one of these reads its guidance, "
        + "so write nothing you would not show to every user.";

    /// <summary>A type's heading.</summary>
    public static string TypeHeading(string type) => type switch
    {
        NegotiationTypes.Sale => "Sale",
        NegotiationTypes.Rental => "Rental",
        NegotiationTypes.Service => "Service",
        NegotiationTypes.Exchange => "Exchange",
        _ => "Every other trade"
    };

    public const string InUse = "In use";
    public const string NotInUse = "Not in use";
    public const string BuiltIn = "Built in";
    public const string NoName = "(no name)";

    public const string Name = "Name";
    public const string Guidance = "Guidance";
    public const string MaxRounds = "Rounds at most";
    public const string EndsAfter = "Ends after";
    public const string AcceptedTerms = "Accepted terms";
    public const string StricterAfterDeal = "Stricter after a deal";
    public const string Accepts = "Accepts";
    public const string Type = "Type";
    public const string Version = "Version";
    public const string Updated = "Updated";

    public const string NoLimit = "No limit";
    public const string NoTerms = "None";
    public const string NoGuidance = "None";
    public const string Yes = "Yes";
    public const string No = "No";

    /// <summary>A platform default's copies always wait for their person on an accept (task document 2.9).</summary>
    public const string AcceptsAlwaysWait = "Always wait for the person";

    public static string Minutes(int minutes)
    {
        var text = minutes.ToString("N0", CultureInfo.InvariantCulture) + (minutes == 1 ? " minute" : " minutes");
        return minutes % 1440 == 0
            ? text + " (" + (minutes / 1440).ToString("N0", CultureInfo.InvariantCulture) + (minutes == 1440 ? " day)" : " days)")
            : text;
    }

    public const string MaxRoundsHint = "A whole number from 1 to 100. Leave empty for no limit.";
    public const string EndsAfterHint = "Minutes from when a copy is made, from 1 to 525,600. 20,160 minutes is 14 days.";
    public const string AcceptedTermsHint = "One term per line, at most 20. An accept of an offer with other terms waits for the person.";
    public const string GuidanceHint = "At most 10,000 characters. No email address, link or phone number.";
    public const string NameHint = "At most 500 characters. No email address, link or phone number.";
    public const string TypeHint = "Fixed once the default is added.";

    public const string Edit = "Edit";
    public const string Save = "Save";
    public const string Saving = "Saving…";
    public const string Cancel = "Cancel";
    public const string Use = "Use for its type";
    public const string Delete = "Delete";
    public const string Deleting = "Deleting…";

    public const string AddHeading = "Add a default strategy";
    public const string Add = "Add";
    public const string Adding = "Adding…";

    public const string DeleteTitle = "Delete this default strategy?";
    public const string DeleteBody = "It is not in use. Copies already made from it keep its text. It can't be brought back here.";

    public const string Saved = "Changes saved.";
    public const string Added = "Default strategy added. It is not in use until you choose it.";
    public const string Chosen = "This default is now in use for its type.";
    public const string Deleted = "Default strategy deleted.";
    public const string NotSaved = "Your changes were not saved. Check the fields marked.";
    public const string Refused = "You can't do that. Nothing was changed.";
    public const string Retry = "That didn't go through. Nothing was changed. Try again.";
    public const string Gone = "This default strategy was deleted. Reload the page.";
    public const string TokenRefused = "The delete was not confirmed in time. Nothing was deleted. Try again.";
}
