using Dealoware.Domain.Prohibited;

namespace Dealoware.Api.Admin;

/// <summary>
/// T23e (A5, task document 3.11): the words of screen S-E4 "Prohibited list". The task document gives
/// <see cref="FromNowOn"/>, <see cref="PhotosAlwaysHeld"/> and <see cref="PicturesBlocked"/>; every other sentence is new copy, kept
/// in one place to be replaced. The 409 of a stale change is the console's
/// (<see cref="AdminEditCopy.Conflict"/>). No sentence repeats what was sent.
/// </summary>
public static class AdminProhibitedListCopy
{
    public const string Lede =
        "What a listing may not be about. A listing with a word set to Block is refused; one with a word set to Hold waits for you. "
        + "A category's own name matches nothing: its words do. A word without an outcome of its own takes its category's.";

    /// <summary>The task document's line.</summary>
    public const string FromNowOn =
        "A change counts for listings created or edited from now on, with their photos. "
        + "Listings already published are not checked again.";

    /// <summary>The task document's line, beside the categories Weapons and Controlled substances.</summary>
    public const string PhotosAlwaysHeld = "Photos of these are always held for you.";

    /// <summary>The task document's line, beside the category for pictures while it is set to Block.</summary>
    public const string PicturesBlocked =
        "Clear nudity in a photo is refused. Gore, hate symbols and doubtful nudity are always held for you.";

    /// <summary>The same line while that category is set to Hold: clear nudity is held too (task document 3.6).</summary>
    public const string PicturesHeld =
        "Clear nudity in a photo is held for you. Gore, hate symbols and doubtful nudity are always held for you.";

    /// <summary>What the photo check does with photos of a category; null for one it does not use.</summary>
    public static string? PhotosOf(ProhibitedEntry category)
    {
        if (category.Id == ProhibitedListStart.Weapons || category.Id == ProhibitedListStart.ControlledSubstances)
            return PhotosAlwaysHeld;
        if (category.Id == ProhibitedListStart.SexualGoryOrHatefulPictures)
            return category.Outcome == ProhibitedOutcome.Block ? PicturesBlocked : PicturesHeld;
        return null;
    }

    public const string NoCategoryHeading = "Words without a category";
    public const string NoWords = "No words.";

    public const string Word = "Word or phrase";
    public const string WordHint =
        "1 to 100 characters. Capitals, accents and punctuation make no difference, and the plural with s or es is found too.";
    public const string CategoryName = "Name";
    public const string CategoryNameHint = "1 to 100 characters. The name itself matches nothing.";
    public const string Category = "Category";
    public const string NoCategory = "No category";
    public const string Outcome = "Outcome";
    public const string CategoryOutcomeHint = "For every word of the category that has no outcome of its own.";
    public const string Actions = "Actions";

    public const string Block = "Block";
    public const string Hold = "Hold";

    /// <summary>The choice of a word with no outcome of its own.</summary>
    public const string ItsCategorys = "Its category's";

    /// <summary>Beside the outcome a word takes from its category.</summary>
    public const string FromCategory = "from its category";

    public static string OutcomeName(string outcome) => outcome == ProhibitedOutcome.Block ? Block : Hold;

    public const string AddWord = "Add a word";
    public const string AddCategory = "Add a category";
    public const string EditWord = "Edit a word";
    public const string EditCategory = "Edit a category";
    public const string Edit = "Edit";
    public const string Save = "Save";
    public const string Saving = "Saving…";
    public const string Cancel = "Cancel";
    public const string Delete = "Delete";
    public const string Deleting = "Deleting…";

    public const string DeleteTitle = "Delete this from the list?";
    public const string DeleteBody =
        "It no longer counts for listings created or edited from now on. It can't be brought back here, but you can add it again.";

    // ---- What the page says after a change ----

    public const string Added = "Added to the list.";
    public const string Saved = "Changes saved.";
    public const string Deleted = "Deleted from the list.";
    public const string NotSaved = "Your changes were not saved. Check the fields marked.";
    public const string Refused = "You can't do that. Nothing was changed.";
    public const string Retry = "That didn't go through. Nothing was changed. Try again.";
    public const string Gone = "This was deleted from the list. Reload the page.";
    public const string TokenRefused = "The delete was not confirmed in time. Nothing was deleted. Try again.";

    // ---- The rules (ProhibitedListRules) ----

    public const string KindUnknown = "Choose a category or a word.";
    public const string KindFixed = "A word stays a word, and a category a category.";
    public const string TextEmpty = "Enter at least one letter or digit.";
    public const string TextLong = "Enter at most 100 characters.";
    public const string TextUnreadable = "Enter one line of text, without control characters.";
    public const string TextRepeated = "This is on the list already. Capitals, accents and punctuation make no difference.";
    public const string OutcomeUnknown = "Choose Hold or Block.";
    public const string OutcomeMissing = "Choose Hold or Block. Only a word in a category can take its category's.";
    public const string CategoryInCategory = "A category cannot be in another category.";
    public const string CategoryUnknown = "Choose a category of the list.";
    public const string ListFull = "The list is full: 1,000 words and categories. Delete one before you add another.";
    public const string CategoryHasWords = "This category still has words. Delete them, or move them to another category, first.";
    public const string CategoryOfThePhotoCheck = "The photo check uses this category, so it cannot be deleted.";

    /// <summary>The member of the body a broken rule is about, and its sentence; no member: the whole write is refused (409).</summary>
    public static (string? Member, string Sentence) Of(ProhibitedListProblem problem) => problem switch
    {
        ProhibitedListProblem.UnknownKind => ("kind", KindUnknown),
        ProhibitedListProblem.EmptyText => ("text", TextEmpty),
        ProhibitedListProblem.LongText => ("text", TextLong),
        ProhibitedListProblem.Repeated => ("text", TextRepeated),
        ProhibitedListProblem.UnknownOutcome => ("outcome", OutcomeUnknown),
        ProhibitedListProblem.NoOutcome => ("outcome", OutcomeMissing),
        ProhibitedListProblem.CategoryInCategory => ("categoryId", CategoryInCategory),
        ProhibitedListProblem.UnknownCategory => ("categoryId", CategoryUnknown),
        ProhibitedListProblem.ListFull => (null, ListFull),
        ProhibitedListProblem.CategoryHasWords => (null, CategoryHasWords),
        ProhibitedListProblem.CategoryOfThePhotoCheck => (null, CategoryOfThePhotoCheck),
        _ => throw new ArgumentOutOfRangeException(nameof(problem), problem, null)
    };
}
