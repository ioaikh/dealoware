namespace Dealoware.Api.Admin;

/// <summary>
/// Copy of the signed-in console shell and of the pages built on it in T04.
/// Titles follow "{Screen} · Dealoware admin" (TD-ADM-UI-na-X03).
/// Nav labels, the skip link, S-D3's sentence and the signed-out sentence are
/// the test design's (TD-ADM-UI-na-X03, TD-ADM-179, TD-ADM-UI-auth-17); the
/// stat labels are Spec §6's counts. The lists' columns, search and filter
/// labels, empty states, paging and chips are the test design's
/// (TD-ADM-UI-na-B01 to B15, X04) or draft #39's; the statuses are the
/// status-list note's. Words written new are marked "New copy".
/// </summary>
public static class AdminConsoleCopy
{
    public const string TitleSuffix = " · Dealoware admin";

    /// <summary>The name above the nav, as draft #39 had it; the titles carry it too.</summary>
    public const string Brand = "Dealoware admin";

    public const string SkipLink = "Skip to main content";

    /// <summary>The nav's accessible name, as draft #39 had it.</summary>
    public const string NavLabel = "Admin";

    public const string NavStats = "Stats";
    public const string NavParticipants = "Participants";
    public const string NavArtifacts = "Artifacts";
    public const string NavNegotiations = "Negotiations";

    /// <summary>T23e (A2, task document 3.10): the listings with an open hold; the page is Artifacts, filtered.</summary>
    public const string NavHeldListings = "Held listings";
    public const string NavOffers = "Offers";
    public const string NavSecuritySettings = "Security settings";

    /// <summary>T24 (A3, task document 4.3): the reports queue's nav entry, title and heading.</summary>
    public const string NavReports = "Reports";

    /// <summary>Screen S-E1's nav entry, title and heading (T10 spec §8.3).</summary>
    public const string NavEngineSettings = "Engine settings";

    /// <summary>T63c (A8, task document 2.5): the platform default strategies' nav entry, title and heading.</summary>
    public const string NavDefaultStrategies = "Default strategies";

    /// <summary>T61 (A6, task document 3.3): screen S-E3's nav entry, title and heading.</summary>
    public const string NavFieldChecks = "Field checks";

    /// <summary>T23e (A5, task document 3.11): screen S-E4's nav entry, title and heading.</summary>
    public const string NavProhibitedList = "Prohibited list";

    public const string SignOut = "Sign out";

    // ---- S-B1 Stats (Spec §6) ----

    public const string StatsHeading = "Stats";
    public const string StatParticipants = "Participants";
    public const string StatOpenNegotiations = "Open negotiations";
    public const string StatOffers = "Offers";
    public const string StatAccepts = "Accepts";
    public const string StatDeclines = "Declines";

    /// <summary>"As of {time} ET" (TD-ADM-UI-na-B09), the time as in TD-ADM-UI-na-B15.</summary>
    public const string AsOfPrefix = "As of ";

    /// <summary>Each Stats total links to its list (TD-ADM-UI-na-B09); Refresh counts again.</summary>
    public const string Refresh = "Refresh";

    /// <summary>A total that could not be counted (TD-ADM-UI-na-B09), with Retry.</summary>
    public const string CouldNotLoad = "Couldn't load";

    public const string Retry = "Retry";

    // ---- Lists (S-B2 to S-B5) ----

    /// <summary>Column headings (TD-ADM-UI-na-B01).</summary>
    public const string ColumnName = "Name";
    public const string ColumnId = "ID";
    public const string ColumnStatus = "Status";
    public const string ColumnCreated = "Created";
    public const string ColumnUpdated = "Updated";
    public const string ColumnOwner = "Owner participant";
    public const string ColumnArtifact = "Artifact";
    public const string ColumnParticipants = "Participants";
    public const string ColumnNegotiationId = "Negotiation ID";
    public const string ColumnOffering = "Offering participant";
    public const string ColumnAmount = "Amount";

    /// <summary>Search labels, as draft #39 had them (TD-ADM-UI-na-B07 names the Negotiations one).</summary>
    public const string SearchParticipants = "Search by display name or Core identifier";
    public const string SearchArtifacts = "Search by artifact name";
    public const string SearchNegotiations = "Search by artifact or participant name";
    public const string SearchOffers = "Search by artifact, offering participant, or negotiation id";

    /// <summary>Clears the search (TD-ADM-UI-na-B07).</summary>
    public const string ClearSearch = "Clear";

    /// <summary>Filter labels (TD-ADM-UI-na-B05, draft #39).</summary>
    public const string FilterStatus = "Status";

    /// <summary>T61 (task document 3.3): the artifact list's filter "has an open hold", and its chip.</summary>
    public const string FilterOnHold = "Has an open hold";

    /// <inheritdoc cref="FilterOnHold"/>
    public const string ChipHold = "Hold";

    /// <inheritdoc cref="FilterOnHold"/>
    public const string ChipHoldOpen = "Open";
    public const string FilterParticipant = "Participant";
    public const string FilterOwner = "Owner participant";
    public const string FilterArtifact = "Artifact";
    public const string FilterNegotiationId = "Negotiation ID";
    public const string FilterAmountMin = "Amount min";
    public const string FilterAmountMax = "Amount max";
    public const string FilterCreatedFrom = "Created from";
    public const string FilterCreatedTo = "Created to";
    public const string FilterUpdatedFrom = "Updated from";
    public const string FilterUpdatedTo = "Updated to";

    /// <summary>The search, named on its chip, as draft #39 had it.</summary>
    public const string ChipSearch = "Search";

    /// <summary>The soft-deleted toggle (TD-ADM-UI-na-B08).</summary>
    public const string ShowDeleted = "Show deleted";

    /// <summary>Page size select, as draft #39 had it (TD-ADM-UI-na-B06).</summary>
    public const string PageSize = "Page size";

    /// <summary>Sends the filters typed into the form. New copy.</summary>
    public const string ApplyFilters = "Apply filters";

    /// <summary>Removes one chip: "Remove", named "Remove {filter} filter", as draft #39 had it.</summary>
    public const string RemoveChip = "Remove";

    public static string RemoveChipName(string filter) => "Remove " + filter + " filter";

    public const string ClearAllFilters = "Clear all filters";

    /// <summary>The filter-miss button (TD-ADM-UI-na-B14).</summary>
    public const string ClearFilters = "Clear filters";

    /// <summary>A picker found nothing for the typed text. New copy.</summary>
    public const string NoMatches = "No matches";

    /// <summary>Visually hidden after the sorted column's heading, for screen readers. New copy.</summary>
    public const string SortedDescending = " (sorted descending)";
    public const string SortedAscending = " (sorted ascending)";

    /// <summary>Participant statuses, and Superseded as its badge reads (status-list note; TD-ADM-063).</summary>
    public const string StatusActive = "Active";
    public const string StatusSuspended = "Suspended";

    /// <summary>
    /// T24 (task document 4): the reason boxes and their notes. The suspension's note stands beside
    /// every box whose text the person reads.
    /// </summary>
    public const string SuspensionReasonLabel = "Reason for the suspension";
    public const string SuspensionReasonHint = "The person will read this. Do not say who reported it, and do not write names, emails or phone numbers.";
    public const string ReinstatementReasonLabel = "Reason for the reinstatement";
    public const string ReinstatementReasonHint = "Kept in the audit log for good. Do not write names, emails or phone numbers.";

    /// <summary>
    /// T24 (task document 4.1): the confirm dialog a save of the edit page opens over a suspension or
    /// a reinstatement. It says what will happen; <paramref name="name"/> is the participant's.
    /// </summary>
    public static string SuspendTitle(string name) => "Suspend participant " + name + "?";
    public static string ReinstateTitle(string name) => "Reinstate participant " + name + "?";

    public const string SuspendEffects =
        "They are signed out everywhere within a minute. Their listings leave search. Their negotiations stay open."
        + " Every open report about them is settled.";

    public const string ReinstateEffects =
        "They can sign in again at once. Their listings are in search again. Their negotiations stay as they are.";

    public const string SuspendParticipant = "Suspend participant";
    public const string Suspending = "Suspending…";
    public const string ReinstateParticipant = "Reinstate participant";
    public const string Reinstating = "Reinstating…";

    /// <summary>T24 (task document 4.2): a suspended participant's record, beside its status.</summary>
    public const string SuspendedAt = "Suspended at";
    public const string SuspensionReason = "Suspension reason";
    public const string SupersededLabel = "Superseded (countered)";

    /// <summary>The badge beside the status of a soft-deleted row (TD-ADM-UI-na-B08).</summary>
    public const string Deleted = "Deleted";

    /// <summary>Paging (TD-ADM-UI-na-B06).</summary>
    public const string Previous = "Previous";
    public const string Next = "Next";

    public static string PageName(int page) => "Page " + page.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>"Showing 101–200 of 1,234" (TD-ADM-UI-na-B06).</summary>
    public static string Showing(int first, int last, int total)
        => "Showing " + Count(first) + "–" + Count(last) + " of " + Count(total);

    /// <summary>The polite announcement after a search, filter, sort or page change (TD-ADM-UI-na-B07).</summary>
    public static string Results(int total) => Count(total) + " results";

    /// <summary>Empty table (TD-ADM-UI-na-B14): "No {type} yet."</summary>
    public static string NoneYet(string type) => "No " + type + " yet.";

    /// <summary>Filter miss (TD-ADM-UI-na-B14).</summary>
    public const string NoResults = "No results match these filters.";

    /// <summary>A list that could not be read (TD-ADM-UI-na-X04): "We couldn't load {type}."</summary>
    public static string CouldNotLoadList(string type) => "We couldn't load " + type + ".";

    /// <summary>A value the record does not have: a dash. New copy.</summary>
    public const string NoValue = "—";

    // ---- Details (S-B6) ----

    /// <summary>Detail headings. New copy.</summary>
    public const string ParticipantDetails = "Participant details";
    public const string ArtifactDetails = "Artifact details";
    public const string NegotiationDetails = "Negotiation details";
    public const string OfferDetails = "Offer details";

    /// <summary>Back to the list with its state (TD-ADM-UI-na-B06), as draft #39 had it.</summary>
    public const string BackToList = "Back to list";

    /// <summary>
    /// Detail labels that are not already a column heading. New copy, except
    /// Ends at and Terms (TD-ADM-UI-na-B10) and Intent (the artifact's field).
    /// </summary>
    public const string CoreIdentifier = "Core identifier";
    public const string LoginEmail = "Login email";
    public const string ContactEmail = "Contact email";
    public const string Intent = "Intent";
    public const string SubjectEntities = "Subject entities";
    public const string Description = "Description";
    public const string PartyA = "Participant A";
    public const string PartyB = "Participant B";
    public const string EndsAt = "Ends at";
    public const string Receiving = "Receiving participant";
    public const string Terms = "Terms";

    private static string Count(int n) => n.ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("en-US"));

    // ---- S-D3 ----

    /// <summary>S-D3's title. New copy.</summary>
    public const string NotFoundTitle = "Page not found" + TitleSuffix;

    public const string NotFoundHeading = "We can't find that page.";

    /// <summary>S-D3's link to Stats. New copy.</summary>
    public const string GoToStats = "Go to Stats";

    public static string Title(string screen) => screen + TitleSuffix;

    // ---- S-D1 and S-D2: the audit log (T07) ----

    /// <summary>The nav entry (TD-ADM-UI-na-X03); also S-D1's title, heading and table caption.</summary>
    public const string NavAuditLog = "Audit log";

    /// <summary>Under S-D1's heading, as draft #42 had it.</summary>
    public const string AuditLede = "Read-only record of admin authentication and entity changes. This log cannot be edited or deleted.";

    /// <summary>
    /// Column headings (TD-ADM-UI-na-X02). Action and Entity type also name
    /// their filters and chips; all six label the entry page's fields.
    /// </summary>
    public const string AuditColumnTime = "Time (ET)";
    public const string AuditColumnActor = "Actor";
    public const string AuditColumnAction = "Action";
    public const string AuditColumnEntityType = "Entity type";
    public const string AuditColumnEntityId = "Entity ID";
    public const string AuditColumnOutcome = "Outcome";

    /// <summary>Filter labels, as draft #42 had them: every entity type, and the range of days.</summary>
    public const string AuditAllTypes = "All types";
    public const string AuditFilterFrom = "From";
    public const string AuditFilterTo = "To";

    /// <summary>"No audit entries yet." and "We couldn't load the audit log.", as draft #42 had them.</summary>
    public const string AuditEntriesType = "audit entries";
    public const string AuditLogType = "the audit log";

    /// <summary>The outcome as the Outcome column words it. New copy.</summary>
    public const string AuditOutcomeSuccess = "Success";
    public const string AuditOutcomeFailure = "Failure";
    public const string AuditOutcomeDenied = "Denied";

    /// <summary>S-D2: its title and heading, its way back and its two sections, as draft #42 had them.</summary>
    public const string AuditEntry = "Audit entry";
    public const string BackToAuditLog = "Back to audit log";
    public const string AuditEntryHeading = "Entry";
    public const string AuditBeforeAfter = "Before and after";
    public const string AuditBefore = "Before";
    public const string AuditAfter = "After";

    /// <summary>The marker on a field whose before and after differ (TD-ADM-UI-na-X02).</summary>
    public const string AuditChanged = "Changed";

    /// <summary>A side with no fields to show, as draft #42 had it.</summary>
    public const string AuditNoFields = "No allowed fields.";

    /// <summary>The first characters of the keyed hash of the IP, as draft #42 named it.</summary>
    public const string AuditIpPrefix = "IP HMAC prefix";

    /// <summary>The failure reason class of an entry (Spec §10 Context). New copy.</summary>
    public const string AuditReason = "Reason";

    // ---- Edit mode on the detail pages (T05, A7 Step 9: UXR-B14 to B17) ----
    // From the test design: Save, Cancel, "Saving…", "Changes saved.",
    // "Discard your changes?", Discard, Keep editing, Reload, Retry, "Nothing
    // was changed.", "You can't do that.", the Expire dialog's title, body,
    // buttons, "Expiring…" and "Negotiation {ID} expired.". The field
    // sentences and the 409 are the edit API's own (AdminEditCopy). Words
    // written new are marked "New copy".

    /// <summary>Turns a detail page into its edit mode. New copy.</summary>
    public const string Edit = "Edit";

    public const string Save = "Save";
    public const string Saving = "Saving…";
    public const string CancelEdit = "Cancel";
    public const string ChangesSaved = "Changes saved.";

    public const string DiscardTitle = "Discard your changes?";
    public const string Discard = "Discard";
    public const string KeepEditing = "Keep editing";

    /// <summary>Heads the error summary above the fields. New copy.</summary>
    public const string ErrorSummaryTitle = "Your changes were not saved.";

    /// <summary>A change the server refused with the generic 400: the test design's two sentences.</summary>
    public const string EditRefused = "You can't do that. Nothing was changed.";

    public const string NothingChanged = "Nothing was changed.";
    public const string Reload = "Reload";

    /// <summary>Field labels in edit mode. New copy, except Description and Owner participant (already the page's).</summary>
    public const string DisplayNameLabel = "Display name";
    public const string SubjectEntity = "Subject entity";
    public const string EntityNameLabel = "Name";

    /// <summary>After the label of a field that must have a value (TD-ADM-UI-na-B10: required marked with text). New copy.</summary>
    public const string RequiredSuffix = " (required)";

    /// <summary>Under Ends at: the zone the time is typed in. New copy.</summary>
    public const string EndsAtHint = "Eastern Time (ET).";

    /// <summary>Close (new copy, as the Expire dialog words it) and Expire (UXR-B14).</summary>
    public const string CloseNegotiation = "Close negotiation";
    public const string Closing = "Closing…";
    public const string ExpireNegotiation = "Expire negotiation";
    public const string Expiring = "Expiring…";

    /// <summary>The second button of the Close and Expire dialogs (UXR-B14).</summary>
    public const string DialogCancel = "Cancel";

    public static string CloseNegotiationTitle(string id) => "Close negotiation " + id + "?";
    public static string ExpireNegotiationTitle(string id) => "Expire negotiation " + id + "?";
    public static string NegotiationClosed(string id) => "Negotiation " + id + " closed.";
    public static string NegotiationExpired(string id) => "Negotiation " + id + " expired.";

    /// <summary>
    /// The body of the Close and Expire dialogs, from the server's count
    /// (UXR-B14): "3 open offers will be cancelled.", "No open offers will be
    /// cancelled."; the one-offer form is new copy.
    /// </summary>
    public static string OpenOffersCancelled(int count) => count switch
    {
        0 => "No open offers will be cancelled.",
        1 => "1 open offer will be cancelled.",
        _ => Count(count) + " open offers will be cancelled."
    };

    /// <summary>An offer's one admin change (E12). New copy.</summary>
    public const string CancelOffer = "Cancel offer";
    public const string Cancelling = "Cancelling…";
    public const string KeepOffer = "Keep offer";
    public const string CancelOfferBody = "Its amount, currency and terms stay as sent. Cancelled is final.";

    public static string CancelOfferTitle(string id) => "Cancel offer " + id + "?";

    /// <summary>T61: beside the status of a listing that is not Held but has an open hold.</summary>
    public const string OnHold = "On hold";

    /// <summary>T61: the row of a listing's page that says why it is on hold.</summary>
    public const string Hold = "Hold";
    public const string HoldSince = "since";

    /// <summary>
    /// T61 (task document 2.4, 2.6), T23e (A2, task document 3.10): which check holds the listing, about
    /// which kind of field, and why; of a listed word, the word as the prohibited list has it.
    /// </summary>
    public static string HoldWhy(string? source, string? field, string? reason, string? word = null)
    {
        var by = source switch
        {
            Dealoware.Domain.Artifacts.ListingHold.SourceFieldCheck => "Field check",
            Dealoware.Domain.Artifacts.ListingHold.SourceProhibitedList => NavProhibitedList,
            _ => source
        };
        var about = Dealoware.Domain.FieldChecks.FieldKinds.IsKind(field) ? AdminFieldChecksCopy.KindName(field!) : field;
        return $"{by}, {about}: {(word is null ? HoldReason(reason) : $"“{word}”")}";
    }

    /// <summary>T23e (task document 3.10): under a hold's findings, the listed words it did not keep.</summary>
    public static string HoldLeftOut(int count) => count == 1 ? "1 more listed word" : count.ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("en-US")) + " more listed words";

    /// <summary>T23e (task document 3.8): an edit took the last finding away; the hold waits for the operator all the same.</summary>
    public const string HoldNothingLeft = "Nothing matches any more. It stays on hold until you release it.";

    private static string? HoldReason(string? code) => code switch
    {
        Dealoware.Domain.FieldChecks.FieldCheckReasons.NotListed => "the text is on no list",
        Dealoware.Domain.FieldChecks.FieldCheckReasons.LowConfidence => "the outside service was not sure enough",
        Dealoware.Domain.FieldChecks.FieldCheckReasons.Timeout => "the outside service did not answer in time",
        Dealoware.Domain.FieldChecks.FieldCheckReasons.Error => "the outside service failed",
        Dealoware.Domain.FieldChecks.FieldCheckReasons.OverLimit => "the text did not fit in the call to the outside service",
        Dealoware.Domain.FieldChecks.FieldCheckReasons.Capped => "the calls of the day were used up",
        Dealoware.Domain.FieldChecks.FieldCheckReasons.Locked => "the outside service is off or has no key",
        Dealoware.Domain.FieldChecks.FieldCheckReasons.ContactDetails => "it looks like a contact detail, so it was not sent",
        Dealoware.Domain.FieldChecks.FieldCheckReasons.NotAsked => "the outside service was not asked",
        Dealoware.Domain.Artifacts.ListingDoubt.ListedWord => "a listed word",
        _ => code
    };

    /// <summary>T61 (task document 2.6): the release of a listing on hold, and its dialog.</summary>
    public const string ReleaseListing = "Release listing";
    public const string Releasing = "Releasing…";
    public const string KeepOnHold = "Keep on hold";
    public const string ReleaseListingTitle = "Release this listing?";
    public const string ReleaseHeldBody = "It becomes Active: search shows it, and it takes negotiations and accepts again. Its owner is told.";
    public static string ReleaseKeepsStatusBody(string status) => $"It stays {status} and is no longer on hold. Offers on it can be accepted again.";
    public const string ListingReleased = "Listing released.";
    public static string OfferCancelled(string id) => "Offer " + id + " cancelled.";

    /// <summary>T23e (A2, task document 3.10): under the reason of a removal from the listing's own page.</summary>
    public const string RemovalReasonHint = "The listing's owner will read this.";

    // ---- T23 (A2, task document 3.10): the photos on a listing's own page ----

    public const string Photos = "Photos";
    public const string NoPhotos = "This listing has no photos.";
    public const string PhotoNotLoaded = "This photo could not be loaded. Reload the page to try again.";
    public static string PhotoName(int number, int count) => $"Photo {number} of {count}" + (number == 1 ? ", the cover" : string.Empty);
    public static string RemovePhotoNumber(int number) => $"{AdminReportCopy.RemovePhoto} {number}";

    // ---- The listing limit (T10, spec §7 and §8): S-E1 and the participant's own limit ----
    // New copy, to be approved before the release. The rules' sentences are the edit API's own
    // (AdminEditCopy); "listing limit setting" is the name they give the setting.

    /// <summary>The setting's label on S-E1, and the participant's own limit on S-B6.</summary>
    public const string ListingLimit = "Listing limit";

    /// <summary>Under S-E1's heading.</summary>
    public const string EngineSettingsLede = "Settings for the whole engine. Every change is written to the audit log.";

    /// <summary>Under the setting's input.</summary>
    public const string ListingLimitHint =
        "The most listings a participant can hold, unless they have a limit of their own. A whole number from 1 to 10,000. "
        + "Listings that are not completed or removed count. Lowering it removes no listing; it only stops new ones.";

    /// <summary>S-E1 with no setting stored: the engine uses the default (spec §8.2).</summary>
    public static string ListingLimitSettingMissing(int defaultLimit)
        => "No listing limit setting is stored, so the default of "
           + defaultLimit.ToString(System.Globalization.CultureInfo.InvariantCulture) + " is in use.";

    /// <summary>T13 (spec §11.4): S-E1's second row.</summary>
    public const string PauseLimit = "Pause limit";

    /// <summary>T13 (spec §11.4): the pause limit's one-line hint, on S-E1 and under its input.</summary>
    public const string PauseLimitHint =
        "How many days a negotiation may stay paused after another negotiation agreed the item, before it is closed. A whole number from 1 to 90.";

    /// <summary>The pause limit's Edit on S-E1, by its name, beside the listing limit's Edit. New copy.</summary>
    public const string EditPauseLimit = "Edit pause limit";

    /// <summary>The pause limit as S-E1 shows it.</summary>
    public static string PauseLimitDays(int days)
        => days.ToString(System.Globalization.CultureInfo.InvariantCulture) + (days == 1 ? " day" : " days");

    /// <summary>S-E1 with no pause limit stored: the engine uses the default (spec §9.1).</summary>
    public static string PauseLimitSettingMissing(int defaultDays)
        => "No pause limit setting is stored, so the default of " + PauseLimitDays(defaultDays) + " is in use.";

    /// <summary>T18 (task document §2.12): each speed limit's name on S-E1, by its key.</summary>
    public static string SpeedLimitName(string key) => key switch
    {
        Dealoware.Domain.Speed.SpeedLimit.KeyPerMinuteKey => "Calls a minute per key",
        Dealoware.Domain.Speed.SpeedLimit.ParticipantChangesPerMinuteKey => "Changing calls a minute per participant",
        Dealoware.Domain.Speed.SpeedLimit.ParticipantSearchesPerMinuteKey => "Searches a minute per participant",
        Dealoware.Domain.Speed.SpeedLimit.AddressPerMinuteKey => "Calls a minute per address",
        Dealoware.Domain.Speed.SpeedLimit.StartsPerDayKey => "Negotiation starts per participant in 24 hours",
        Dealoware.Domain.Speed.SpeedLimit.PlatformPerMinuteKey => "Platform calls a minute",
        Dealoware.Domain.Speed.SpeedLimit.PhotoSlotsPerDayKey => "New photos per participant in 24 hours",
        _ => key,
    };

    /// <summary>T18: each speed limit's hint, on S-E1 and under its input.</summary>
    public static string SpeedLimitHint(string key) => key switch
    {
        Dealoware.Domain.Speed.SpeedLimit.KeyPerMinuteKey =>
            "The most calls one API key (or its tokens) can make in a clock minute. A whole number from 60 to 1,000,000. A change applies within a minute.",
        Dealoware.Domain.Speed.SpeedLimit.ParticipantChangesPerMinuteKey =>
            "The most changing calls (POST, PUT, PATCH, DELETE) one participant can make in a clock minute, across all its keys. A whole number from 10 to 1,000,000. A change applies within a minute.",
        Dealoware.Domain.Speed.SpeedLimit.ParticipantSearchesPerMinuteKey =>
            "The most searches one participant can make in a clock minute, across all its keys. A whole number from 5 to 1,000,000. A change applies within a minute.",
        Dealoware.Domain.Speed.SpeedLimit.AddressPerMinuteKey =>
            "The most calls from one network address in a clock minute, signed in or not, the admin console included. A whole number from 300 to 1,000,000. A change applies within a minute.",
        Dealoware.Domain.Speed.SpeedLimit.StartsPerDayKey =>
            "The most negotiations one participant can start in any 24 hours. A whole number from 1 to 1,000,000. A change applies within a minute.",
        Dealoware.Domain.Speed.SpeedLimit.PlatformPerMinuteKey =>
            "The most signed calls the Platform can make in a clock minute, all of them together, in place of their addresses' limit; it carries the whole website. A whole number from 300 to 1,000,000. A change applies within a minute.",
        Dealoware.Domain.Speed.SpeedLimit.PhotoSlotsPerDayKey =>
            "The most photos one participant can begin to add in any 24 hours, over all its listings, deleted ones included. A whole number from 1 to 1,000,000. A change applies at once.",
        _ => string.Empty,
    };

    /// <summary>T18: a speed limit's Edit on S-E1, by its name.</summary>
    public static string EditSpeedLimit(string key) => "Edit " + SpeedLimitName(key).ToLowerInvariant();

    /// <summary>T18: S-E1 with no row stored for a speed limit: the default in use.</summary>
    public static string SpeedLimitSettingMissing(int defaultValue)
        => "No setting is stored, so the default of "
           + defaultValue.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + " is in use. Saving a value stores it.";

    /// <summary>T22 (task document 2.9): the heading of S-E1's assistant settings.</summary>
    public const string AssistantHeading = "The assistant";

    /// <summary>T22: each assistant setting's name on S-E1, by its key.</summary>
    public static string AssistantSettingName(string key) => key switch
    {
        Dealoware.Domain.Settings.AssistantSetting.EveryAcceptWaitsKey => "Every accept waits",
        Dealoware.Domain.Settings.AssistantSetting.RoundLimitKey => "Assistant rounds per negotiation",
        Dealoware.Domain.Settings.AssistantSetting.DailyCallLimitKey => "Assistant calls per negotiation in a day",
        Dealoware.Domain.Settings.AssistantSetting.SafetyLimitKey => "Assistant calls per participant in a day",
        Dealoware.Domain.Settings.AssistantSetting.PrivateAdditionsWaitKey => "Private additions wait",
        _ => key,
    };

    /// <summary>T22: each assistant setting's hint, on S-E1 and under its input.</summary>
    public static string AssistantSettingHint(string key) => key switch
    {
        Dealoware.Domain.Settings.AssistantSetting.EveryAcceptWaitsKey =>
            "When on, every accept an assistant makes waits for its owner to approve it. On or off. A change applies to the next accept.",
        Dealoware.Domain.Settings.AssistantSetting.RoundLimitKey =>
            "The most offers and counters one side's assistant can make in one negotiation. A whole number from 1 to 100. A change applies within a minute.",
        Dealoware.Domain.Settings.AssistantSetting.DailyCallLimitKey =>
            "The most calls one side's assistant can make on one negotiation in a UTC day, reads included. A whole number from 1 to 10,000. A change applies within a minute.",
        Dealoware.Domain.Settings.AssistantSetting.SafetyLimitKey =>
            "The most calls one participant's assistants can make in a UTC day, across all its negotiations. A whole number from 1 to 1,000,000. A change applies within a minute.",
        Dealoware.Domain.Settings.AssistantSetting.PrivateAdditionsWaitKey =>
            "When on, what an assistant adds to its owner's private notes waits for the owner to approve it; when off, it is added at once. What it adds to public notes always waits. On or off. A change applies to the next addition.",
        _ => string.Empty,
    };

    /// <summary>T22: an assistant setting's Edit on S-E1, by its name.</summary>
    public static string EditAssistantSetting(string key) => "Edit " + AssistantSettingName(key).ToLowerInvariant();

    /// <summary>T61 (task document 3.3): the heading of S-E1's field check settings.</summary>
    public const string FieldChecksHeading = "Field checks";

    /// <summary>T61: each field check setting's name on S-E1, by its key.</summary>
    public static string FieldCheckSettingName(string key) => key switch
    {
        Dealoware.Domain.Settings.FieldCheckSetting.OfferTermsContactCheckKey => "Contact check of offer terms",
        Dealoware.Domain.Settings.FieldCheckSetting.ListingContactCheckKey => "Contact check of listings",
        Dealoware.Domain.Settings.FieldCheckSetting.JevKey => "Ask Jev (TypeSafe AI)",
        Dealoware.Domain.Settings.FieldCheckSetting.ModelKey => "Ask the AI model (Anthropic)",
        Dealoware.Domain.Settings.FieldCheckSetting.DailyCallsKey => "Outside calls in a day",
        _ => key,
    };

    /// <summary>
    /// T61 (task document 2.4): what goes to an outside service with the words, and which of them stay
    /// here. Only what <c>ListingContactRules</c> finds stays; a hidden contact detail is what the
    /// service is there to find, so it goes. T47: the text of a public knowledge file goes too, an
    /// assistant's suggestion for one before its owner has approved it.
    /// </summary>
    private const string WhatIsSent =
        "The words of a listing, its locations included, the intent of a start and the text of public notes are sent to ";

    /// <inheritdoc cref="WhatIsSent"/>
    private const string WhatIsNotSent =
        "What an assistant suggests for public notes is sent before its owner approves it. "
        + "Nothing of the account, no price and no date is sent with them. "
        + "A text in which the engine's own rules find an email address, a link or a phone number is never sent. "
        + "A contact detail written another way, such as a number in words or a handle, can be sent, because finding it is what the service is for.";

    /// <summary>
    /// T61 (task document 2.2, 2.4, 3.3): what each field check setting does, beside it on S-E1: for an
    /// outside service, what is sent and to whom; for the listings' check, that off also turns off
    /// the search for hidden contact details.
    /// </summary>
    public static string FieldCheckSettingAbout(string key) => key switch
    {
        Dealoware.Domain.Settings.FieldCheckSetting.OfferTermsContactCheckKey =>
            "When on, an offer's terms and a strategy's accepted terms cannot hold an email address, a link or a phone number. A change acts on the next offer.",
        Dealoware.Domain.Settings.FieldCheckSetting.ListingContactCheckKey =>
            "When on, a listing's texts and the intent of a start cannot hold an email address, a link or a phone number. "
            + "Off also turns off the search for hidden contact details by the outside services, in public notes too. "
            + "Public notes themselves can never hold an email address, a link or a phone number, whatever this says. "
            + "A change acts on the next listing, start or change of public notes.",
        Dealoware.Domain.Settings.FieldCheckSetting.JevKey =>
            "When on, a chain on the Field checks page can ask Jev. " + WhatIsSent + "TypeSafe AI, another company. "
            + WhatIsNotSent,
        Dealoware.Domain.Settings.FieldCheckSetting.ModelKey =>
            "When on, a chain on the Field checks page can ask the AI model. " + WhatIsSent + "Anthropic, another company. "
            + WhatIsNotSent,
        Dealoware.Domain.Settings.FieldCheckSetting.DailyCallsKey =>
            "The most calls the engine makes to each outside service in a UTC day. Past it a text is not sure. A whole number from 0 to 100,000. A change acts on the next call.",
        _ => string.Empty,
    };

    /// <summary>T61: the edit button's words for a field check setting.</summary>
    public static string EditFieldCheckSetting(string key) => key switch
    {
        Dealoware.Domain.Settings.FieldCheckSetting.JevKey => "Edit asking Jev",
        Dealoware.Domain.Settings.FieldCheckSetting.ModelKey => "Edit asking the AI model",
        _ => "Edit " + FieldCheckSettingName(key).ToLowerInvariant(),
    };

    /// <summary>T22, T47, T61: a setting that is on or off, as S-E1 shows it, and its two choices.</summary>
    public const string SettingOn = "On";

    /// <inheritdoc cref="SettingOn"/>
    public const string SettingOff = "Off";

    /// <summary>T22, T47, T61: S-E1 with no row stored for a setting that is on or off: its default is in use.</summary>
    public static string SwitchSettingMissing(bool on)
        => $"No setting is stored, so the default, {(on ? "on" : "off")}, is in use. Saving a value stores it.";

    /// <summary>A participant with no limit of their own: the setting applies.</summary>
    public const string ListingLimitFromSetting = "Uses the listing limit setting";

    /// <summary>Under the participant's own limit's input.</summary>
    public const string ListingLimitOverrideHint = "Leave empty to use the listing limit setting. Otherwise a whole number from 1 to 10,000.";
}
