using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Dealoware.Application.Artifacts.Dtos;
using Dealoware.Domain.Artifacts;
using Dealoware.Domain.Negotiations;
using Dealoware.Domain.Participants;
using Dealoware.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dealoware.SearchProof;

/// <summary>The timings of one kind of write.</summary>
public sealed record WriteSummary
{
    public required string Write { get; init; }
    public required int Calls { get; init; }
    public required int Failed { get; init; }
    public required double FirstMs { get; init; }
    public required double MedianMs { get; init; }
    public required double P95Ms { get; init; }
    public required double SlowestMs { get; init; }
}

/// <summary>What <c>writes</c> wrote (spec §13.8, item 7). No pass mark: the numbers go to the owner.</summary>
public sealed record WritesResult
{
    public required List<WriteSummary> Writes { get; init; }

    /// <summary>The length of each text column of the listing at the caps, and the caps.</summary>
    public required Dictionary<string, long> CapListingTexts { get; init; }
}

/// <summary>
/// <c>writes</c> (spec §13.8, item 7): on the filled table, the time of 200 listing creates,
/// 200 owner edits and 200 offer writes; and of a pause, an edit of the text, an offer write and
/// the refill of one listing, on a listing whose text columns are at the caps, each done
/// <see cref="CapRepeats"/> times. Creates, edits, pauses and offers are real calls to the
/// engine, timed whole at the client, as the searches are. The refill is the engine's own pass,
/// run here against the database, timed for one stale listing. Two participants are written
/// for it: an owner, whose listing limit is raised for the 200 creates, and a buyer.
/// <para>
/// The offers' negotiations start from the listing (T12 spec §11.5): the buyer sends the
/// listing and the first partner of its intent, and the listing's owner is the other party.
/// The filled table's owners have no participant rows, so one active row is written for each
/// sampled owner that has none, before the starts and not timed. A start that is not 201 stops
/// the step: the timings never lose their negotiations silently.
/// </para>
/// </summary>
public static class WriteTimer
{
    public const int Count = 200;
    public const int CapRepeats = 20;

    public static async Task<WritesResult> TimeAsync(
        ProofDatabase database, ProofWords words, MakeResult made, Uri engine, ProofFiles files, TextWriter log, CancellationToken cancellationToken)
    {
        var (_, ownerKey) = await DataMaker.AddParticipantAsync(database, "Speed proof writer", listingLimit: 10_000, cancellationToken);
        var (_, buyerKey) = await DataMaker.AddParticipantAsync(database, "Speed proof buyer", listingLimit: null, cancellationToken);
        using var owner = Client(engine, ownerKey);
        using var buyer = Client(engine, buyerKey);
        // Ordinary listings of the same shapes as the data, from another seed; the engine gives each its own time.
        var planner = new ListingPlanner(made.Seed + 1, 10_000, words, made.CallerSub);
        var results = new List<WriteSummary>();

        // 200 creates, then 200 owner edits of them.
        var created = new List<(Guid Id, string ETag, CreateArtifactRequest Body)>();
        var times = new List<(double Ms, bool Ok)>();
        for (var i = 0; i < Count; i++)
        {
            var body = RequestOf(planner.Plan(planner.Listings - 1 - i));
            var (ms, response) = await TimedAsync(owner, HttpMethod.Post, "/artifacts", body, null, cancellationToken);
            using (response)
            {
                times.Add((ms, response.IsSuccessStatusCode));
                if (response.IsSuccessStatusCode)
                    created.Add((await IdOfAsync(response, cancellationToken), response.Headers.ETag!.Tag, body));
            }
        }

        results.Add(Summary("listing create", times));
        await log.WriteLineAsync($"Creates: {created.Count} of {Count}.");

        times = [];
        foreach (var (id, etag, body) in created)
        {
            var edited = body with { Entities = body.Entities!.Select((e, k) => k == 0 ? e with { Name = e.Name + " edited" } : e).ToList() };
            var (ms, response) = await TimedAsync(owner, HttpMethod.Put, $"/artifacts/{id}", edited, etag, cancellationToken);
            using (response)
                times.Add((ms, response.IsSuccessStatusCode));
        }

        results.Add(Summary("owner edit", times));

        // 200 offer writes, each on a listing of the filled table, in a negotiation the buyer
        // starts first from the listing, its owner the other party (T12 spec §11.5).
        var listings = await SampleListingsAsync(database, made, Count, cancellationToken);
        var ownerRows = await AddOwnerRowsAsync(database, listings.Select(l => l.Owner), cancellationToken);
        await log.WriteLineAsync($"Owners: {ownerRows} participant rows written for the sampled listings' owners.");
        var negotiations = new List<Guid>();
        foreach (var listing in listings)
            negotiations.Add(await StartNegotiationAsync(buyer, listing.Id, listing.Intent, cancellationToken));

        times = [];
        foreach (var negotiation in negotiations)
        {
            var (ms, response) = await TimedAsync(buyer, HttpMethod.Post, $"/negotiations/{negotiation}/offers", Offer(), null, cancellationToken);
            using (response)
                times.Add((ms, response.IsSuccessStatusCode));
        }

        results.Add(Summary("offer write", times));
        await log.WriteLineAsync($"Offers: {negotiations.Count} negotiations started.");

        // The listing at the caps: created, then an offer, an edit of the text, a pause and a refill, each repeated.
        var cap = CapListing(words);
        var (_, capResponse) = await TimedAsync(owner, HttpMethod.Post, "/artifacts", cap, null, cancellationToken);
        Guid capId;
        string capETag;
        using (capResponse)
        {
            if (!capResponse.IsSuccessStatusCode)
                throw new ProofException($"The listing at the caps was refused: {(int)capResponse.StatusCode}.");
            capId = await IdOfAsync(capResponse, cancellationToken);
            capETag = capResponse.Headers.ETag!.Tag;
        }

        var capTexts = await CapTextsAsync(database, capId, cancellationToken);
        var capNegotiation = await StartNegotiationAsync(buyer, capId, cap.Intent!, cancellationToken);

        times = [];
        for (var k = 0; k < CapRepeats; k++)
        {
            var (ms, response) = await TimedAsync(buyer, HttpMethod.Post, $"/negotiations/{capNegotiation}/offers", Offer(), null, cancellationToken);
            using (response)
            {
                times.Add((ms, response.IsSuccessStatusCode));
                if (response.IsSuccessStatusCode)
                {
                    var offerId = await IdOfAsync(response, cancellationToken);
                    using var decline = await owner.PostAsync($"/offers/{offerId}/decline", null, cancellationToken);
                }
            }
        }

        results.Add(Summary("offer write, listing at the caps", times));

        times = [];
        for (var k = 0; k < CapRepeats; k++)
        {
            var edited = cap with { Entities = cap.Entities!.Select((e, n) => n == 0 ? e with { Name = (k % 2 == 0 ? "Z" : "Y") + e.Name![1..] } : e).ToList() };
            var (ms, response) = await TimedAsync(owner, HttpMethod.Put, $"/artifacts/{capId}", edited, capETag, cancellationToken);
            using (response)
            {
                times.Add((ms, response.IsSuccessStatusCode));
                if (response.Headers.ETag is { } tag)
                    capETag = tag.Tag;
            }
        }

        results.Add(Summary("edit of the text, listing at the caps", times));

        times = [];
        for (var k = 0; k < CapRepeats; k++)
        {
            var (ms, response) = await TimedAsync(owner, HttpMethod.Post, $"/artifacts/{capId}/pause", null, null, cancellationToken);
            using (response)
                times.Add((ms, response.IsSuccessStatusCode));
            using var resume = await owner.PostAsync($"/artifacts/{capId}/resume", null, cancellationToken);
        }

        results.Add(Summary("pause, listing at the caps", times));

        times = [];
        for (var k = 0; k < CapRepeats; k++)
        {
            await database.ExecuteAsync($"UPDATE \"Artifacts\" SET \"{ListingSearchRules.MarkColumn}\" = NULL WHERE \"Id\" = @id", cancellationToken, ("id", capId));
            await using var context = database.Context();
            var watch = Stopwatch.StartNew();
            var pass = await SearchTextRefill.RunAsync(context, cancellationToken: cancellationToken);
            watch.Stop();
            times.Add((watch.Elapsed.TotalMilliseconds, pass.Listings == 1 && pass.StaleLeft == 0));
        }

        results.Add(Summary("refill of one listing, listing at the caps", times));

        var result = new WritesResult { Writes = results, CapListingTexts = capTexts };
        await files.WriteAsync(ProofFiles.Writes, result);
        return result;
    }

    private static HttpClient Client(Uri engine, string key)
    {
        var client = new HttpClient { BaseAddress = engine, Timeout = TimeSpan.FromSeconds(120) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("ApiKey", key);
        return client;
    }

    private static async Task<(double Ms, HttpResponseMessage Response)> TimedAsync(
        HttpClient client, HttpMethod method, string path, object? body, string? ifMatch, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
            request.Content = new StringContent(JsonSerializer.Serialize(body, body.GetType()), Encoding.UTF8, "application/json");
        if (ifMatch is not null)
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        var watch = Stopwatch.StartNew();
        var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        await response.Content.LoadIntoBufferAsync(cancellationToken);
        watch.Stop();
        return (watch.Elapsed.TotalMilliseconds, response);
    }

    private static async Task<Guid> IdOfAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken));
        return json.RootElement.GetProperty("id").GetGuid();
    }

    private static object Offer() => new { amount = 100m, currency = "USD", terms = "speed proof" };

    /// <summary>
    /// The intent the buyer sends on a listing (T12 spec §11.5, rule 3): the first partner of the
    /// listing's intent in the engine's own table, or <c>buy</c> when the intent is not in it.
    /// </summary>
    public static string CallerIntentFor(string listingIntent)
        => IntentComplement.PartnersOf(listingIntent) is [var first, ..] ? first : "buy";

    /// <summary>
    /// The start of T12 (spec §3.2): the listing and the caller's own intent, nothing else. The
    /// owner is the other party. Anything but 201 stops the step, naming the status.
    /// </summary>
    public static async Task<Guid> StartNegotiationAsync(HttpClient caller, Guid listing, string listingIntent, CancellationToken cancellationToken)
    {
        using var response = await caller.PostAsJsonAsync("/negotiations", new
        {
            artifactId = listing,
            callerIntent = CallerIntentFor(listingIntent)
        }, cancellationToken);
        if (response.StatusCode != System.Net.HttpStatusCode.Created)
            throw new ProofException($"A negotiation could not be started on listing {listing}: HTTP {(int)response.StatusCode}, not 201.");
        return await IdOfAsync(response, cancellationToken);
    }

    /// <summary>A listing of the write timings' sample, with its intent and its owner.</summary>
    public sealed record SampledListing(Guid Id, string Intent, string Owner);

    /// <summary>Listings of the filled table, spread over it, Active and not the caller's, each with its intent and owner.</summary>
    public static async Task<List<SampledListing>> SampleListingsAsync(ProofDatabase database, MakeResult made, int count, CancellationToken cancellationToken)
    {
        var percent = Math.Clamp(count * 400.0 / made.Listings, 0.01, 100);
        await using var connection = await database.OpenAsync(cancellationToken);
        var rows = await ProofDatabase.RowsAsync(connection,
            $"SELECT \"Id\", \"Intent\", \"OwnerParticipantId\" FROM \"Artifacts\" TABLESAMPLE SYSTEM ({percent.ToString(System.Globalization.CultureInfo.InvariantCulture)}) REPEATABLE (7) "
            + $"WHERE {ListingSearchRules.ActiveCondition} AND \"OwnerParticipantId\" <> @c LIMIT {count}",
            cancellationToken, ("c", made.CallerSub));
        return rows.Select(r => new SampledListing((Guid)r[0]!, (string)r[1]!, (string)r[2]!)).ToList();
    }

    /// <summary>
    /// One active participant row for each owner that has none (T12 spec §11.5, rule 2), written
    /// straight to the database as <see cref="DataMaker.AddParticipantAsync"/> writes
    /// participants: its <c>Sub</c> the owner's ID, and its <c>Id</c> the ID inside it. The
    /// filled table's owners have no rows, and after T12 a start on a listing whose owner has
    /// none is refused. Owners that have a row are left as they are. Returns the rows written.
    /// </summary>
    public static async Task<int> AddOwnerRowsAsync(ProofDatabase database, IEnumerable<string> owners, CancellationToken cancellationToken)
    {
        var wanted = owners.Distinct(StringComparer.Ordinal).ToList();
        await using var context = database.Context();
        var existing = await context.Participants.Where(p => wanted.Contains(p.Sub)).Select(p => p.Sub).ToListAsync(cancellationToken);
        var missing = wanted.Except(existing, StringComparer.Ordinal).ToList();
        foreach (var owner in missing)
        {
            const string prefix = "participant:";
            if (!owner.StartsWith(prefix, StringComparison.Ordinal) || !Guid.TryParseExact(owner[prefix.Length..], "D", out var id))
                throw new ProofException("A sampled listing's owner is not a participant ID of the form participant:<GUID>.");
            var participant = Participant.Create("Speed proof owner");
            var entry = context.Entry(participant);
            entry.Property(p => p.Id).CurrentValue = id;
            entry.Property(p => p.Sub).CurrentValue = owner;
            entry.State = EntityState.Added;
        }

        await context.SaveChangesAsync(cancellationToken);
        return missing.Count;
    }

    private static async Task<Dictionary<string, long>> CapTextsAsync(ProofDatabase database, Guid id, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenAsync(cancellationToken);
        var row = (await ProofDatabase.RowsAsync(connection,
            "SELECT length(\"SearchNames\"), length(\"SearchDescriptions\"), length(\"SearchProperties\"), pg_column_size(\"SearchWords\") FROM \"Artifacts\" WHERE \"Id\" = @id",
            cancellationToken, ("id", id))).Single();
        return new Dictionary<string, long>(StringComparer.Ordinal)
        {
            ["SearchNames (cap 5,000)"] = Convert.ToInt64(row[0], System.Globalization.CultureInfo.InvariantCulture),
            ["SearchDescriptions (cap 20,000)"] = Convert.ToInt64(row[1], System.Globalization.CultureInfo.InvariantCulture),
            ["SearchProperties (cap 20,000)"] = Convert.ToInt64(row[2], System.Globalization.CultureInfo.InvariantCulture),
            ["SearchWords (bytes)"] = Convert.ToInt64(row[3], System.Globalization.CultureInfo.InvariantCulture)
        };
    }

    private static WriteSummary Summary(string write, IReadOnlyList<(double Ms, bool Ok)> times)
    {
        if (times.Count == 0)
            return new WriteSummary { Write = write, Calls = 0, Failed = 0, FirstMs = 0, MedianMs = 0, P95Ms = 0, SlowestMs = 0 };
        var ms = times.Select(t => Math.Round(t.Ms, 3)).ToList();
        return new WriteSummary
        {
            Write = write,
            Calls = times.Count,
            Failed = times.Count(t => !t.Ok),
            FirstMs = ms[0],
            MedianMs = ProofStats.Median(ms),
            P95Ms = ProofStats.Percentile95(ms),
            SlowestMs = ms.Max()
        };
    }

    /// <summary>A planned listing as the create's request.</summary>
    public static CreateArtifactRequest RequestOf(PlannedListing listing)
        => new()
        {
            Entities = listing.Entities.Select(e => new CreateSubjectEntityDto
            {
                Name = e.Name,
                Description = e.Description,
                Properties = e.Properties.Select(p => new CreatePropertyDto { Name = p.Name, Type = p.Type, Value = p.Value }).ToList(),
                Facts = []
            }).ToList(),
            Intent = listing.Intent,
            Values = listing.Values.Select(v => new CreateValueDto { Amount = v.Amount, Currency = v.Currency }).ToList(),
            Locations = [],
            TimePeriods = listing.Periods.Select(p => new CreateTimePeriodDto { Start = p.Start, End = p.End }).ToList(),
            Category = listing.Category,
            Location = listing.State is null ? null : new CreateLocationDto { State = listing.State, City = listing.City, Zip = listing.Zip }
        };

    /// <summary>
    /// A listing whose three text columns are at their caps (spec §9.1): five entities with a
    /// name and a description of 4,096 characters, and two properties each with a name of 1,000
    /// and a value of 1,024 characters, all of ordinary words, as many different as the list holds.
    /// </summary>
    public static CreateArtifactRequest CapListing(ProofWords words)
    {
        var next = 0;
        string Text(int length)
        {
            var text = new StringBuilder();
            while (true)
            {
                var word = words.Background[next++ % words.Background.Count];
                if (text.Length + 1 + word.Length > length)
                    break;
                if (text.Length > 0)
                    text.Append(' ');
                text.Append(word);
            }

            return text.ToString();
        }

        return new CreateArtifactRequest
        {
            Entities = Enumerable.Range(0, 5).Select(_ => new CreateSubjectEntityDto
            {
                Name = Text(SubjectEntity.MaxTextLength),
                Description = Text(SubjectEntity.MaxTextLength),
                Properties = Enumerable.Range(0, 2).Select(_ => new CreatePropertyDto { Name = Text(1000), Type = "text", Value = Text(1024) }).ToList(),
                Facts = []
            }).ToList(),
            Intent = "sell",
            Values = [new CreateValueDto { Amount = 100, Currency = "USD" }],
            Locations = [],
            TimePeriods = [],
            Category = "goods"
        };
    }
}
