namespace Dealoware.Api.Admin;

/// <summary>
/// Sentences the admin edit API answers with (A7 Step 9). The edit page (a
/// later piece) shows them beside the field named by the key. Each one states
/// a rule; none repeats a value that was sent or that is stored.
/// <para>
/// The exact wording is still open (test design OQ6): no document gives it,
/// so these are new sentences, kept in one place to be replaced.
/// </para>
/// </summary>
public static class AdminEditCopy
{
    /// <summary>Key for a message about the request as a whole, not one field.</summary>
    public const string FormKey = "form";

    public const string NoChanges = "No changes.";

    /// <summary>The 409: the record is not as it was when this change was prepared.</summary>
    public const string Conflict = "This record changed after you opened it. Reload it and try again.";

    public const string DisplayNameTooLong = "Enter a display name of at most 256 characters.";

    /// <summary>PostgreSQL cannot store the character U+0000 in text (<c>StoredText</c>).</summary>
    public const string DisplayNameHasNul = "Enter a display name without the character U+0000.";
    public const string ActiveNotChosen = "Choose Active or Suspended.";

    /// <summary>T24 (A4, ADM-2, task document 3.1, 4): a suspension and a reinstatement each need a reason.</summary>
    public const string ReasonRequired = "Write a reason.";
    public const string ReasonTooLong = "Enter a reason of at most 500 characters.";
    public const string ReasonHasNul = "Enter a reason without the character U+0000.";
    public const string ReasonWithoutChange = "A reason goes only with a change between Active and Suspended.";

    public const string NameRequired = "Name is required.";
    public const string NameTooLong = "Enter a name of at most 4096 characters.";
    public const string DescriptionTooLong = "Enter a description of at most 4096 characters.";
    public const string NameHasNul = "Enter a name without the character U+0000.";
    public const string DescriptionHasNul = "Enter a description without the character U+0000.";
    public const string OwnerNotChosen = "Choose an existing participant.";

    /// <summary>T61 (task document 2.5): the contact rules' refusal of a name or a description.</summary>
    public const string TextHasContactDetails =
        "This text cannot contain contact details (an email address, a link or a phone number).";

    /// <summary>T61: the refused list's, which the operator keeps, so the way out is there.</summary>
    public const string TextHasRefusedWord =
        "This text holds a word on the refused list of the field checks. Take the word off the list first, or write the text another way.";

    /// <summary>T23 (task document 3.7): a word that the prohibited list blocks.</summary>
    public const string TextHasProhibitedWord =
        "This text holds a word that the prohibited list blocks. Change the list first, or write the text another way.";

    /// <summary>T61: any other refusal by the chain.</summary>
    public const string TextNotAccepted = "The field check did not accept this text. Write it another way.";

    /// <summary>T13 spec §11.3, item 1 (decision 91): the owner move of a Reserved listing.</summary>
    public const string OwnerMoveReserved =
        "This listing is reserved by a deal. It cannot be moved to another owner until its owner completes or reopens it.";

    /// <summary>
    /// T13 spec §11.3, item 2 (decision 91): the owner move of a listing with
    /// <paramref name="live"/> stored negotiations that are Open or Paused and not soft-deleted.
    /// </summary>
    public static string OwnerMoveLive(int live) => live == 1
        ? "This listing has 1 open or paused negotiation. Close it first, then move the listing."
        : $"This listing has {live} open or paused negotiations. Close them first, then move the listing.";

    public const string EndsAtInvalid = "Enter a valid end time.";
    public const string EndsAtNotAfterStart = "Ends at must be after Starts at.";

    /// <summary>The listing-limit setting's rule (T10 spec §8.3).</summary>
    public const string ListingLimitInvalid = "The listing limit must be a whole number from 1 to 10,000.";

    /// <summary>The pause-limit setting's rule (T13 spec §11.4, §12 row 10).</summary>
    public const string PauseLimitInvalid = "The pause limit must be a whole number of days from 1 to 90.";

    /// <summary>T18 (task document §2.12): the rule of each of the five speed limits, with its minimum (review fix S2).</summary>
    public static string SpeedLimitInvalid(string key)
        => $"This speed limit must be a whole number from {Dealoware.Domain.Speed.SpeedLimit.MinOf(key).ToString("N0", System.Globalization.CultureInfo.InvariantCulture)} to 1,000,000.";

    /// <summary>T22 (task document 2.9): the rule of each of the assistant's three limits.</summary>
    public static string AssistantLimitInvalid(string key)
        => $"This limit must be a whole number from {Dealoware.Domain.Settings.AssistantSetting.MinOf(key).ToString("N0", System.Globalization.CultureInfo.InvariantCulture)} "
           + $"to {Dealoware.Domain.Settings.AssistantSetting.MaxOf(key).ToString("N0", System.Globalization.CultureInfo.InvariantCulture)}.";

    /// <summary>T61 (task document 2.2, 2.4): each of the four field check switches takes on or off.</summary>
    public const string FieldCheckSwitchInvalid = "This setting must be on or off.";

    /// <summary>T61 (task document 2.4): the rule of the daily cap of outside calls.</summary>
    public const string FieldCheckDailyCallsInvalid = "The calls in a day must be a whole number from 0 to 100,000.";

    /// <summary>T61 (task document 3.3): an outside service cannot be turned on while the engine has no key for it.</summary>
    public const string FieldCheckNoKey = "No key is set for this service.";

    /// <summary>T22 (task document 2.9, 3.3), T47 (2.9): the rule of each of the assistant's switches.</summary>
    public static string AssistantSwitchInvalid(string key) => AdminConsoleCopy.AssistantSettingName(key) + " must be on or off.";

    /// <summary>A participant's own listing limit's rule (T10 spec §8.4).</summary>
    public const string ListingLimitOverrideInvalid =
        "Leave empty to use the listing limit setting, or give a whole number from 1 to 10,000.";
}
