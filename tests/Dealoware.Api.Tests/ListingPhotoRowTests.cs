using System.Reflection;
using System.Text.RegularExpressions;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.FieldAcl;
using Dealoware.Domain.Prohibited;

namespace Dealoware.Api.Tests;

/// <summary>
/// T23a (E1.5, task document 3.2, 3.3, 4): a photo's row by itself: the slot, the photo shown, the
/// delete, and what counts for the limit of 10 (T23-02's unit half). Every write
/// of a photo's row, a hold's and a prohibited entry's sets <c>UpdatedAt</c>, which is how the restore
/// test knows a row that has changed: each writing method of the three entities, and each update of
/// their tables in the source. And T23-70's field classes: who reads and removes a photo, and who keeps the list.
/// </summary>
public class ListingPhotoRowTests
{
    private const string Sub = "participant:t23-owner";

    private static readonly DateTimeOffset At = new(2027, 1, 5, 14, 0, 0, TimeSpan.Zero);

    [Fact]
    public void T23_02_ASlot_HasARandomId_AndNothingElseSet()
    {
        var listing = Guid.NewGuid();
        var photo = ListingPhoto.Slot(listing, Sub, At.ToOffset(TimeSpan.FromHours(-5)));

        Assert.Equal((listing, Sub, At, At, 0u), (photo.ArtifactId, photo.RequestedBySub, photo.CreatedAt, photo.UpdatedAt, photo.Version));
        Assert.All(new object?[] { photo.ShownAt, photo.Width, photo.Height, photo.DeletedAt, photo.SweptAt }, Assert.Null);
        Assert.NotEqual(photo.Id, ListingPhoto.Slot(listing, Sub, At).Id);
        Assert.Throws<ArgumentException>(() => ListingPhoto.Slot(Guid.Empty, Sub, At));
        Assert.Throws<ArgumentException>(() => ListingPhoto.Slot(listing, " ", At));
    }

    [Fact]
    public void T23_02_APhoto_IsShownOnce_WithItsSize_AndNotAfterItsDelete()
    {
        var photo = ListingPhoto.Slot(Guid.NewGuid(), Sub, At);
        Assert.Throws<ArgumentOutOfRangeException>(() => photo.Show(0, 1, At));
        Assert.Throws<ArgumentOutOfRangeException>(() => photo.Show(1, -1, At));
        Assert.Equal((null, 0u), (photo.ShownAt, photo.Version));

        Assert.True(photo.Show(2048, 1536, At.AddMinutes(9)));
        Assert.Equal(
            (At.AddMinutes(9), 2048, 1536, At.AddMinutes(9), 1u),
            (photo.ShownAt, photo.Width, photo.Height, photo.UpdatedAt, photo.Version));
        Assert.False(photo.Show(480, 360, At.AddMinutes(10)));
        Assert.Equal((At.AddMinutes(9), 2048, 1u), (photo.UpdatedAt, photo.Width, photo.Version));

        var gone = ListingPhoto.Slot(Guid.NewGuid(), Sub, At);
        Assert.True(gone.Delete(At.AddMinutes(1)));
        Assert.False(gone.Show(1, 1, At.AddMinutes(2)));
        Assert.Equal((null, null, At.AddMinutes(1), 1u), (gone.ShownAt, gone.Width, gone.UpdatedAt, gone.Version));
    }

    [Fact]
    public void T23_02_WhatCountsForTheLimit_IsASlotYoungerThan21Minutes_AndAShownPhoto()
    {
        Assert.Equal(
            (10, TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(20), TimeSpan.FromMinutes(21)),
            (ListingPhoto.MaxPerListing, ListingPhoto.UploadAddressLifetime, ListingPhoto.SlotLifetime, ListingPhoto.SlotCounts));

        var end = At.AddMinutes(20);
        var photo = ListingPhoto.Slot(Guid.NewGuid(), Sub, At);
        Assert.True(photo.IsOpen(end.AddTicks(-1)) && photo.Counts(end.AddTicks(-1)));
        // An "uploaded" of the last second is still at work: the place is free a minute later.
        Assert.False(photo.IsOpen(end));
        Assert.True(photo.Counts(end) && photo.Counts(end.AddMinutes(1).AddTicks(-1)));
        Assert.False(photo.Counts(end.AddMinutes(1)));

        Assert.True(photo.Show(1, 1, At.AddMinutes(1)));
        Assert.False(photo.IsOpen(At.AddMinutes(2)));
        Assert.True(photo.Counts(At.AddMinutes(2)) && photo.Counts(At.AddDays(30)));

        Assert.True(photo.Delete(At.AddDays(30)));
        Assert.False(photo.Counts(At.AddDays(30)));

        var slot = ListingPhoto.Slot(Guid.NewGuid(), Sub, At);
        Assert.True(slot.Delete(At.AddMinutes(1)));
        Assert.False(slot.IsOpen(At.AddMinutes(2)) || slot.Counts(At.AddMinutes(2)));
    }

    [Fact]
    public void ADelete_WorksOnce_AndKeepsWhatThePhotoWas()
    {
        var photo = ListingPhoto.Slot(Guid.NewGuid(), Sub, At);
        Assert.True(photo.Show(2, 1, At.AddMinutes(1)));
        Assert.True(photo.Delete(At.AddHours(1)));
        Assert.False(photo.Delete(At.AddHours(2)));
        Assert.Equal(
            (At.AddMinutes(1), At.AddHours(1), At.AddHours(1), null, 2u),
            (photo.ShownAt, photo.DeletedAt, photo.UpdatedAt, photo.SweptAt, photo.Version));
    }

    [Fact]
    public void TheCleanUp_MarksThePhotoDeleted_IfItIsNot_AndWorksOnce()
    {
        var slot = ListingPhoto.Slot(Guid.NewGuid(), Sub, At);
        Assert.True(slot.Sweep(At.AddHours(1)));
        Assert.False(slot.Sweep(At.AddHours(2)));
        Assert.False(slot.Show(1, 1, At.AddHours(2)));
        Assert.Equal((At.AddHours(1), At.AddHours(1), At.AddHours(1), 1u), (slot.SweptAt, slot.DeletedAt, slot.UpdatedAt, slot.Version));

        var gone = ListingPhoto.Slot(Guid.NewGuid(), Sub, At);
        Assert.True(gone.Delete(At.AddMinutes(1)) && gone.Sweep(At.AddMinutes(11)));
        Assert.Equal((At.AddMinutes(11), At.AddMinutes(1), At.AddMinutes(11), 2u), (gone.SweptAt, gone.DeletedAt, gone.UpdatedAt, gone.Version));
    }

    // ---- UpdatedAt: every write of the three rows ------------------------------------------------

    /// <summary>Each writing method, by type and name: the row it is called on and the call, at the time given.</summary>
    private static readonly Dictionary<(Type Type, string Method), Func<DateTimeOffset, object>> Writes = new()
    {
        [(typeof(ListingPhoto), nameof(ListingPhoto.Show))] = now => Did(ListingPhoto.Slot(Guid.NewGuid(), Sub, At), p => p.Show(2, 1, now)),
        [(typeof(ListingPhoto), nameof(ListingPhoto.Delete))] = now => Did(ListingPhoto.Slot(Guid.NewGuid(), Sub, At), p => p.Delete(now)),
        [(typeof(ListingHold), nameof(ListingHold.SetFindings))] = now => Did(ListingHold.Open(Guid.NewGuid(), Doubt, At), h => { h.SetFindings(Doubt, told: true, now); return true; }),
        [(typeof(ListingPhoto), nameof(ListingPhoto.Sweep))] = now => Did(ListingPhoto.Slot(Guid.NewGuid(), Sub, At), p => p.Sweep(now)),
        [(typeof(ListingHold), nameof(ListingHold.End))] = now => Did(ListingHold.Open(Guid.NewGuid(), Doubt, At), h => h.End(ListingHold.EndedByOperator, now)),
        [(typeof(ProhibitedEntry), nameof(ProhibitedEntry.Change))] = now => Did(ProhibitedEntry.Term("one", null, ProhibitedOutcome.Hold, At), e => { e.Change("two", null, ProhibitedOutcome.Hold, now); return true; }),
        [(typeof(ProhibitedEntry), nameof(ProhibitedEntry.Delete))] = now => Did(ProhibitedEntry.Term("one", null, ProhibitedOutcome.Hold, At), e => e.Delete(now)),
    };

    private static readonly ListingHoldFindings Doubt = ListingHoldFindings.Of(new ListingDoubt(ListingHold.SourceProhibitedList, "subject", "listed"));

    /// <summary>The methods that only read.</summary>
    private static readonly string[] Reads = [nameof(ListingPhoto.Counts), nameof(ListingPhoto.IsOpen), nameof(ListingHold.ReadFindings), nameof(ListingHold.IsTold)];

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
        Assert.Single(UpdatesOfTheThree("var sql = \"UPDATE \\\"ListingPhotos\\\" SET \\\"Width\\\" = 1\";"));
        Assert.Single(UpdatesOfTheThree("""var sql = $"UPDATE \"{ListingPhoto.TableName}\" SET ..." ;"""));
        Assert.Empty(UpdatesOfTheThree("await db.ListingPhotos.CountAsync(); await db.Offers.ExecuteUpdateAsync(s => s);"));
    }

    private static IEnumerable<string> UpdatesOfTheThree(string source)
        => source.Split(';').Where(s =>
            Regex.IsMatch(s, @"\b(ListingPhotos|ListingHolds|ProhibitedEntries|ListingPhoto\.TableName|ListingHold\.TableName|ProhibitedEntry\.TableName)\b", RegexOptions.CultureInvariant)
            && Regex.IsMatch(s, @"\bExecuteUpdate(Async)?\b|\bUPDATE\b", RegexOptions.CultureInvariant));

    // ---- The two field classes -------------------------------------------------------------------

    [Fact]
    public void T23_70_APhoto_IsReadByTheListingsOwner_ReadAndRemovedByTheOperator_AndTheList_IsTheOperatorsAlone()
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
                    Assert.True(policy.Evaluate(caller, FieldClass.ListingPhoto, action, context) == ((action == FieldAction.Read && (isOperator || isOwner)) || (action == FieldAction.Write && isOperator)), what);
                    Assert.True(policy.Evaluate(caller, FieldClass.ProhibitedEntry, action, context) == (isOperator && action != FieldAction.ShareOutbound), what);
                }
    }
}
