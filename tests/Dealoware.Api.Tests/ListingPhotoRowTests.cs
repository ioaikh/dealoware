using System.Reflection;
using System.Text.RegularExpressions;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Prohibited;

namespace Dealoware.Api.Tests;

/// <summary>
/// T23a (E1.5, task document 3.2, 3.3, 4): a photo's row by itself: the slot, "uploaded", the delete,
/// what counts for the limit of 10 (T23-02's unit half) and the moves between the states. Every write
/// of a photo's row, a hold's and a prohibited entry's sets <c>UpdatedAt</c>, which is how the restore
/// test knows a row that has changed: each writing method of the three entities, and each update of
/// their tables in the source. And T23-70's field classes: who reads a photo and who the list.
/// </summary>
public class ListingPhotoRowTests
{
    private const string Sub = "participant:t23-owner";

    private static readonly DateTimeOffset At = new(2027, 1, 5, 14, 0, 0, TimeSpan.Zero);

    [Fact]
    public void T23_02_ASlot_IsUploadingForTenMinutes_WithARandomIdAndNothingElseSet()
    {
        var listing = Guid.NewGuid();
        var photo = ListingPhoto.Slot(listing, Sub, At.ToOffset(TimeSpan.FromHours(-5)));

        Assert.Equal(
            (listing, Sub, ListingPhotoState.Uploading, At, At, At.AddMinutes(10), 0u),
            (photo.ArtifactId, photo.RequestedBySub, photo.State, photo.CreatedAt, photo.UpdatedAt, photo.UploadExpiresAt, photo.Version));
        Assert.Equal((0, 0), (photo.Attempts, photo.Lapses));
        Assert.All(
            new object?[] { photo.RefusedReason, photo.UploadedAt, photo.NextTryAt, photo.LeaseUntil, photo.LastTakenAt, photo.CheckedAt, photo.FilesAttempt, photo.Width, photo.Height, photo.Labels, photo.DeletedAt, photo.SweptAt },
            Assert.Null);
        Assert.NotEqual(photo.Id, ListingPhoto.Slot(listing, Sub, At).Id);
        Assert.Throws<ArgumentException>(() => ListingPhoto.Slot(Guid.Empty, Sub, At));
        Assert.Throws<ArgumentException>(() => ListingPhoto.Slot(listing, " ", At));
    }

    [Fact]
    public void T23_02_Uploaded_StartsTheWait_Once_AndNotPastTheSlotsEnd()
    {
        var photo = ListingPhoto.Slot(Guid.NewGuid(), Sub, At);
        Assert.True(photo.Uploaded(At.AddMinutes(9)));
        Assert.Equal(
            (ListingPhotoState.Checking, At.AddMinutes(9), At.AddMinutes(9), At.AddMinutes(9), 1u),
            (photo.State, photo.UploadedAt, photo.NextTryAt, photo.UpdatedAt, photo.Version));
        Assert.False(photo.Uploaded(At.AddMinutes(9)));

        var late = ListingPhoto.Slot(Guid.NewGuid(), Sub, At);
        Assert.False(late.Uploaded(At.AddMinutes(10)));
        Assert.Equal((ListingPhotoState.Uploading, At, 0u), (late.State, late.UpdatedAt, late.Version));

        var gone = ListingPhoto.Slot(Guid.NewGuid(), Sub, At);
        Assert.True(gone.Delete(At.AddMinutes(1)));
        Assert.False(gone.Uploaded(At.AddMinutes(2)));
    }

    [Fact]
    public void T23_02_WhatCountsForTheLimit_IsASlotNotPastItsEnd_CheckingShownAndHeld()
    {
        var slot = ListingPhoto.Slot(Guid.NewGuid(), Sub, At);
        Assert.True(slot.Counts(At.AddMinutes(10).AddTicks(-1)));
        Assert.False(slot.Counts(At.AddMinutes(10)));

        foreach (var state in ListingPhotoState.All.Except([ListingPhotoState.Uploading]))
        {
            var photo = InState(state);
            Assert.True(photo.Counts(At.AddDays(30)) == (state != ListingPhotoState.Refused), state);
            Assert.True(photo.Delete(At.AddDays(30)));
            Assert.False(photo.Counts(At.AddDays(30)), state);
        }

        Assert.Equal(10, ListingPhoto.MaxPerListing);
    }

    [Fact]
    public void TheMovesBetweenTheStates_AreTheDocumentsTable_AndNoOther()
    {
        (string, string)[] allowed =
        [
            ("uploading", "checking"),
            ("checking", "shown"), ("checking", "held"), ("checking", "refused"),
            ("shown", "held"), ("shown", "refused"),
            ("held", "checking"), ("held", "shown"), ("held", "refused"),
        ];
        var found = ListingPhotoState.All.SelectMany(from => ListingPhotoState.All.Select(to => (from, to))).Where(m => ListingPhotoState.MayMove(m.from, m.to));
        Assert.Equal(allowed.Order(), found.Order());
        Assert.All(ListingPhotoState.All, s => Assert.True(s.Length <= ListingPhotoState.MaxLength, s));
        Assert.Equal($"\"State\" IN ({string.Join(", ", ListingPhotoState.All.Select(s => $"'{s}'"))})", ListingPhoto.StateCheckSql);
        Assert.All(ListingPhotoRefusals.All, r => Assert.True(r.Length <= ListingPhotoRefusals.MaxLength, r));
        Assert.Equal(11, ListingPhotoRefusals.All.Distinct().Count());
    }

    [Fact]
    public void ADelete_WorksFromEveryState_Once_StopsTheWait_AndSendsTheFilesToTheSweepAgain()
    {
        foreach (var state in ListingPhotoState.All)
        {
            var photo = InState(state);
            Set(photo, nameof(ListingPhoto.NextTryAt), At);
            Set(photo, nameof(ListingPhoto.SweptAt), At);
            Assert.True(photo.Delete(At.AddHours(1)), state);
            Assert.Equal((state, At.AddHours(1), null, null), (photo.State, photo.DeletedAt, photo.NextTryAt, photo.SweptAt));
            Assert.False(photo.Delete(At.AddHours(2)), state);
            Assert.Equal(At.AddHours(1), photo.UpdatedAt);
        }
    }

    // ---- UpdatedAt: every write of the three rows ------------------------------------------------

    /// <summary>Each writing method, by type and name: the row it is called on and the call, at the time given.</summary>
    private static readonly Dictionary<(Type Type, string Method), Func<DateTimeOffset, object>> Writes = new()
    {
        [(typeof(ListingPhoto), nameof(ListingPhoto.Uploaded))] = now => Did(ListingPhoto.Slot(Guid.NewGuid(), Sub, At), p => p.Uploaded(now)),
        [(typeof(ListingPhoto), nameof(ListingPhoto.Delete))] = now => Did(ListingPhoto.Slot(Guid.NewGuid(), Sub, At), p => p.Delete(now)),
        [(typeof(ListingHold), nameof(ListingHold.SetFindings))] = now => Did(ListingHold.Open(Guid.NewGuid(), Doubt, At), h => { h.SetFindings(Doubt, told: true, now); return true; }),
        [(typeof(ListingHold), nameof(ListingHold.End))] = now => Did(ListingHold.Open(Guid.NewGuid(), Doubt, At), h => h.End(ListingHold.EndedByOperator, now)),
        [(typeof(ProhibitedEntry), nameof(ProhibitedEntry.Change))] = now => Did(ProhibitedEntry.Term("one", null, ProhibitedOutcome.Hold, At), e => { e.Change("two", null, ProhibitedOutcome.Hold, now); return true; }),
        [(typeof(ProhibitedEntry), nameof(ProhibitedEntry.Delete))] = now => Did(ProhibitedEntry.Term("one", null, ProhibitedOutcome.Hold, At), e => e.Delete(now)),
    };

    private static readonly ListingHoldFindings Doubt = ListingHoldFindings.Of(new ListingDoubt(ListingHold.SourceProhibitedList, "description", ListingDoubt.ListedWord));

    /// <summary>The methods that only read.</summary>
    private static readonly string[] Reads = [nameof(ListingPhoto.Counts), nameof(ListingHold.ReadFindings), nameof(ListingHold.IsTold)];

    private static object Did<T>(T row, Func<T, bool> write) where T : class
    {
        Assert.True(write(row));
        return row;
    }

    [Fact]
    public void T23_70_EveryWritingMethod_OfAPhoto_AHoldAndAProhibitedEntry_SetsUpdatedAt()
    {
        foreach (var type in new[] { typeof(ListingPhoto), typeof(ListingHold), typeof(ProhibitedEntry) })
        {
            // A new method must be added here, with the call that proves it.
            var methods = type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(m => !m.IsSpecialName && !m.IsPrivate && !Reads.Contains(m.Name))
                .Select(m => m.Name).Order(StringComparer.Ordinal);
            Assert.Equal(Writes.Keys.Where(k => k.Type == type).Select(k => k.Method).Order(StringComparer.Ordinal), methods);
            Assert.All(type.GetProperties(), p => Assert.False(p.SetMethod?.IsPublic ?? false, $"{type.Name}.{p.Name}"));
        }

        foreach (var ((type, method), write) in Writes)
        {
            var row = write(At.AddMinutes(5).ToOffset(TimeSpan.FromHours(3)));
            Assert.True(At.AddMinutes(5).Equals(type.GetProperty("UpdatedAt")!.GetValue(row)), $"{type.Name}.{method}");
            if (type.GetProperty("Version") is { } version)
                Assert.True(1u.Equals(version.GetValue(row)), $"{type.Name}.{method}");
        }
    }

    /// <summary>
    /// A tripwire on the source, as the one for deletes (<see cref="DatabaseCheckCommandTests"/>): a
    /// statement that updates one of the three tables without its entity names <c>UpdatedAt</c>.
    /// </summary>
    [Fact]
    public void T23_70_EveryUpdateInTheSource_OfTheThreeTables_NamesUpdatedAt()
    {
        var root = ReleaseMigrationRules.FindRepoRoot();
        Assert.NotNull(root);
        var separator = Path.DirectorySeparatorChar;
        var statements = Directory.GetFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{separator}Migrations{separator}", StringComparison.Ordinal)
                        && !f.Contains($"{separator}obj{separator}", StringComparison.Ordinal)
                        && !f.Contains($"{separator}bin{separator}", StringComparison.Ordinal))
            .SelectMany(f => UpdatesOfTheThree(File.ReadAllText(f)))
            .ToList();
        // The end of a hold at a removal is one, so the scan finds what it should.
        Assert.NotEmpty(statements);
        Assert.All(statements, s => Assert.Contains("UpdatedAt", s, StringComparison.Ordinal));

        Assert.Single(UpdatesOfTheThree("x(); await db.ListingPhotos.Where(p => p.Id == id).ExecuteUpdateAsync(s => s.SetProperty(p => p.SweptAt, at)); y();"));
        Assert.Single(UpdatesOfTheThree("var sql = \"UPDATE \\\"ListingPhotos\\\" SET \\\"Attempts\\\" = 1\";"));
        Assert.Single(UpdatesOfTheThree("""var sql = $"UPDATE \"{ListingPhoto.TableName}\" SET ..." ;"""));
        Assert.Empty(UpdatesOfTheThree("await db.ListingPhotos.CountAsync(); await db.Offers.ExecuteUpdateAsync(s => s);"));
    }

    private static IEnumerable<string> UpdatesOfTheThree(string source)
        => source.Split(';').Where(s =>
            Regex.IsMatch(s, @"\b(ListingPhotos|ListingHolds|ProhibitedEntries|ListingPhoto\.TableName|ListingHold\.TableName|ProhibitedEntry\.TableName)\b", RegexOptions.CultureInvariant)
            && Regex.IsMatch(s, @"\bExecuteUpdate(Async)?\b|\bUPDATE\b", RegexOptions.CultureInvariant));

    // ---- The two field classes -------------------------------------------------------------------

    [Fact]
    public void T23_70_APhoto_IsReadByTheListingsOwnerAndTheOperator_AndTheList_IsTheOperatorsAlone()
    {
        const string other = "participant:t23-other";
        var policy = new FieldPolicy();
        Assert.Equal(["ListingPhoto", "ProhibitedEntry"], new[] { FieldClass.ListingPhoto, FieldClass.ProhibitedEntry }.Select(c => c.Name));
        Assert.True(policy.IsRegistered(FieldClass.ListingPhoto) && policy.IsRegistered(FieldClass.ProhibitedEntry));

        FieldPrincipal[] callers =
        [
            FieldPrincipal.CoreOwner(TestCoreOwner.Email), FieldPrincipal.User(Sub), FieldPrincipal.User(other),
            FieldPrincipal.Agent(Sub), FieldPrincipal.Agent(other), FieldPrincipal.Platform("k1"), FieldPrincipal.Unauthenticated(),
        ];
        FieldResourceContext[] contexts =
        [
            FieldResourceContext.ForSelfProfile(Sub), FieldResourceContext.ForSelfProfile(other), FieldResourceContext.ForSelfProfile(string.Empty),
            FieldResourceContext.ForNegotiation(Sub, other), FieldResourceContext.ForNegotiation(other, Sub),
            FieldResourceContext.ForAcceptedNegotiation(Sub, other), FieldResourceContext.ForAcceptedNegotiation(other, Sub),
        ];
        foreach (var caller in callers)
            foreach (var context in contexts)
                foreach (var action in new[] { FieldAction.Read, FieldAction.Write, FieldAction.List, FieldAction.ShareOutbound })
                {
                    var isOperator = caller.Type == PrincipalType.CoreOwner;
                    var isOwner = !isOperator && caller.GetTypeForContext(context) == PrincipalType.User;
                    var what = $"{caller.Type} {caller.GetTypeForContext(context)} {action}";
                    Assert.True(policy.Evaluate(caller, FieldClass.ListingPhoto, action, context) == (action == FieldAction.Read && (isOperator || isOwner)), what);
                    Assert.True(policy.Evaluate(caller, FieldClass.ProhibitedEntry, action, context) == (isOperator && action != FieldAction.ShareOutbound), what);
                }
    }

    private static ListingPhoto InState(string state)
    {
        var photo = ListingPhoto.Slot(Guid.NewGuid(), Sub, At);
        Set(photo, nameof(ListingPhoto.State), state);
        return photo;
    }

    private static void Set(ListingPhoto photo, string property, object value)
        => typeof(ListingPhoto).GetProperty(property)!.SetValue(photo, value);
}
