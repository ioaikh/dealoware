using Dealoware.Domain.FieldChecks;

namespace Dealoware.Api.Admin;

/// <summary>
/// T61 (A6, task document 3.3): the words of screen S-E3 "Field checks". No document gives them but
/// <see cref="Unchecked"/>, so every other sentence here is new copy, kept in one place to be
/// replaced. The sentences about a chain that breaks a rule are
/// <see cref="FieldCheckChain.Faults"/>'; the 409 of a stale change is the console's
/// (<see cref="AdminEditCopy.Conflict"/>).
/// </summary>
public static class AdminFieldChecksCopy
{
    public const string Lede =
        "Every text of a listing, the intent of a start and the text of public notes are checked before they are stored. "
        + "Each kind of field has a chain: its steps are asked in order, and a text no step is sure of takes the end rule. "
        + "Public notes pass the chain of Description and facts, and are refused where a listing would be held. "
        + "A change acts on the next listing, start or change of public notes; what is already stored is not checked again until it is edited.";

    // ---- The outside services ----

    public const string OutsideHeading = "Outside services";
    public const string OutsideOn = "On";
    public const string OutsideOff = "Off. A step that asks it is not sure.";
    public const string OutsideNoKey = "Off. No key is set for this service. A step that asks it is not sure.";
    public const string OutsideLinkText = "Turn a service on or off in the engine settings";

    // ---- The chains ----

    public const string ChainsHeading = "Chains";

    /// <summary>A kind of field as the page names it.</summary>
    public static string KindName(string kind) => kind switch
    {
        FieldKinds.Intent => "Intent",
        FieldKinds.Subject => "Name",
        FieldKinds.Description => "Description and facts",
        FieldKinds.Property => "Properties",
        FieldKinds.Location => "Location",
        FieldKinds.Value => "Currency or unit",
        _ => "Every kind of field"
    };

    public static string AdapterName(string adapter) => adapter switch
    {
        FieldCheckAdapters.Terms => "Word lists",
        FieldCheckAdapters.Jev => "Jev (TypeSafe AI)",
        FieldCheckAdapters.Model => "AI model (Anthropic)",
        FieldCheckAdapters.AlwaysAllow => "Always allow",
        _ => "Always refuse"
    };

    public static string EndRuleName(string rule) => rule switch
    {
        FieldCheckEndRules.Allow => "Allow",
        FieldCheckEndRules.Hold => "Hold for you",
        _ => "Refuse"
    };

    public static string MoveName(string move) => move == FieldCheckMoves.Stop ? "stop" : "next step";

    /// <summary>What follows each answer of a step, in one line.</summary>
    public static string StepMoves(FieldCheckStep step)
        => $"allowed: {MoveName(step.OnAllow)}; refused: {MoveName(step.OnDeny)}; not sure: {MoveName(step.OnUnsure)}";

    public const string StartingSetup = "Starting setup";
    public const string Changed = "Changed by you";
    public const string Unreadable =
        "The stored chain cannot be read, so the starting setup below is in use. Save a chain to replace it.";

    /// <summary>The document's sentence, under a kind whose end rule is allow while an outside service is on.</summary>
    public const string Unchecked = "Texts too long or not checked are accepted.";

    public const string Steps = "Steps";
    public const string EndRule = "When no step is sure";
    public const string Updated = "Updated";

    public const string Edit = "Edit";
    public const string Save = "Save";
    public const string Saving = "Saving…";
    public const string Cancel = "Cancel";

    public static string StepLabel(int number) => "Step " + number;
    public const string Check = "Check";
    public const string NoStep = "No step";
    public const string OnAllow = "When allowed";
    public const string OnDeny = "When refused";
    public const string OnUnsure = "When not sure";
    public const string StopOption = "Stop";
    public const string NextOption = "Next step";
    public const string StepsHint =
        "One to five steps, each check once. Jev comes before the AI model, and Always allow or Always refuse is only the last step.";
    public const string EndRuleHint =
        "Allow stores the text. Hold stores the listing and keeps it out of search until you release it; a start is refused. Refuse turns the listing or start away.";

    // ---- The entries ----

    public const string TermsHeading = "Word lists";
    public const string TermsLede =
        "A text with a refused word or phrase anywhere in it is refused. A text that is an accepted entry as a whole is accepted. "
        + "Capital letters and punctuation make no difference.";

    public const string IntentsHeading = "Accepted intents";
    public const string IntentsLede = "These words of the intents table are always accepted as an intent. They are part of the engine and are not changed here.";

    public static string ListName(string list) => list == FieldTermLists.Accept ? "Accepted" : "Refused";

    public const string NoAccepted = "No accepted entries.";
    public const string NoRefused = "No refused entries.";

    public const string Word = "Word or phrase";
    public const string Kind = "Kind of field";
    public const string List = "List";
    public const string Added = "Added";
    public const string Actions = "Actions";

    public const string WordHint = "One to 100 letters, digits and spaces. It is kept in small letters, without punctuation.";

    public const string AddHeading = "Add a word";
    public const string Add = "Add";
    public const string Adding = "Adding…";
    public const string Delete = "Delete";
    public const string Deleting = "Deleting…";
    public const string DeleteTitle = "Delete this entry?";
    public const string DeleteBody = "The next listing or start is checked without it.";

    public const string KindInvalid = "Choose a kind of field, or every kind.";
    public const string ListInvalid = "Choose the accepted or the refused list.";
    public const string TermInvalid = "Enter 1 to 100 letters, digits and spaces.";
    public const string TermExists = "This word is already on a list for this kind of field.";
    public const string TooManyTerms = "The lists hold 1,000 entries, the most they can. Delete one first.";

    // ---- The queue ----

    public const string QueueHeading = "Proposed words";
    public const string QueueLede = "Words the AI model proposed for a list. A word does nothing until you approve it; a rejected one is not proposed again.";
    public const string NoProposals = "No proposed words.";
    public const string ProposedFor = "For the list";
    public const string ProposedBy = "Proposed by";
    public const string ProposedAt = "Proposed";
    public const string Approve = "Approve";
    public const string Reject = "Reject";

    public const string AlreadyDecided = "This word was already approved or rejected.";
    public const string ProposalIsEntry = "This word is already on a list for this kind of field. Reject it, or delete the entry first.";

    // ---- What the page says after a change ----

    public const string Saved = "Chain saved.";
    public const string TermAdded = "Word added.";
    public const string TermDeleted = "Entry deleted.";
    public const string Approved = "Word approved and added to its list.";
    public const string Rejected = "Word rejected.";
    public const string NotSaved = "Your changes were not saved. Check the fields marked.";
    public const string Refused = "You can't do that. Nothing was changed.";
    public const string Retry = "That didn't go through. Nothing was changed. Try again.";
    public const string Gone = "It is no longer there. Reload the page.";
}
