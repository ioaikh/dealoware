using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Dealoware.Application.Artifacts.Dtos;
using Dealoware.Application.FieldChecks;

namespace Dealoware.FieldCheckTest;

/// <summary>The times of one kind of write, in milliseconds.</summary>
internal sealed record WriteTimes(string Write, int BodyBytes, int Texts, int Calls, double P50, double P95, double Slowest);

internal sealed record TimingRecord(string Engine, string EngineVersion, DateTimeOffset StartedAt, IReadOnlyList<WriteTimes> Writes);

/// <summary>
/// T61 (task document 2.8, NFR-2): the time of a listing's create and edit as a caller sees it, on a
/// throwaway engine on this computer, for a usual listing and for one near the largest body the engine
/// takes. Each listing is created, edited once and removed, one after another, so the owner's listing
/// limit is never reached. The first ones warm the engine up and are not counted. Run it once against
/// the engine before a change and once after it, on the same database server.
/// </summary>
internal static class ListingTiming
{
    /// <summary>Just under the engine's limit for a body, 1 MB.</summary>
    public const int LargestBytes = 1_000_000;

    private const int WarmUp = 20;

    public static async Task<int> RunAsync(TestOptions options, Func<string, string?> environment, HttpMessageHandler? engine, TextWriter output, CancellationToken cancellationToken)
    {
        if (environment(TestOptions.TimingKeyVariable)?.Trim() is not { Length: > 0 } key)
        {
            output.WriteLine($"No key. Put the API key of a participant of that engine in {TestOptions.TimingKeyVariable}. Nothing was sent.");
            return FieldCheckTestCommand.Refused;
        }

        using var client = new HttpClient(engine ?? new SocketsHttpHandler { UseProxy = false }) { BaseAddress = options.Engine, Timeout = TimeSpan.FromSeconds(60) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("ApiKey", key);

        var started = DateTimeOffset.UtcNow;
        var version = "unknown";
        var writes = new List<WriteTimes>();
        try
        {
            version = (await client.GetFromJsonAsync<JsonElement>("/health", cancellationToken)).GetProperty("version").GetString() ?? version;
            await PairsAsync(client, Usual, WarmUp, null, cancellationToken);
            await PairsAsync(client, Usual, options.Pairs, (writes, "usual listing"), cancellationToken);
            await PairsAsync(client, Largest, options.Pairs / 10, (writes, "largest listing"), cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            output.WriteLine($"The measurement stopped: {ex.Message}");
            return FieldCheckTestCommand.Failed;
        }

        output.WriteLine($"Engine {version}.");
        output.WriteLine($"{"Write",-26}{"Bytes",10}{"Texts",7}{"Calls",7}{"p50 ms",9}{"p95 ms",9}{"Slowest",9}");
        foreach (var w in writes)
        {
            output.WriteLine(string.Create(
                CultureInfo.InvariantCulture, $"{w.Write,-26}{w.BodyBytes,10}{w.Texts,7}{w.Calls,7}{w.P50,9:0.0}{w.P95,9:0.0}{w.Slowest,9:0.0}"));
        }

        output.WriteLine($"Record: {Records.Write(options.RecordFolder, "field-check-timing-" + version, started, new TimingRecord(options.Engine!.ToString(), version, started, writes))}");
        return FieldCheckTestCommand.Passed;
    }

    private static async Task PairsAsync(
        HttpClient client, Func<int, CreateArtifactRequest> make, int count, (List<WriteTimes> Writes, string Name)? keep, CancellationToken cancellationToken)
    {
        var (creates, edits) = (new List<double>(count), new List<double>(count));
        for (var i = 0; i < count; i++)
        {
            var body = make(i);
            using var create = new HttpRequestMessage(HttpMethod.Post, "/artifacts") { Content = JsonContent.Create(body) };
            var (ms, answer, tag) = await SendAsync(client, create, cancellationToken);
            creates.Add(ms);
            var path = $"/artifacts/{answer.GetProperty("id").GetGuid()}";

            var changed = body with { Entities = body.Entities!.Select((e, n) => n == 0 ? e with { Name = e.Name + " edited" } : e).ToList() };
            using var edit = new HttpRequestMessage(HttpMethod.Put, path) { Content = JsonContent.Create(changed) };
            edit.Headers.TryAddWithoutValidation("If-Match", tag);
            edits.Add((await SendAsync(client, edit, cancellationToken)).Milliseconds);

            using var removed = await client.DeleteAsync(path, cancellationToken);
            removed.EnsureSuccessStatusCode();
        }

        if (keep is not { } kept)
            return;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(make(0)).Length;
        var texts = ListingFieldTexts.Of(make(0)).Count;
        kept.Writes.Add(TimesOf(kept.Name + ", create", creates));
        kept.Writes.Add(TimesOf(kept.Name + ", edit", edits));

        WriteTimes TimesOf(string name, List<double> times)
        {
            var ordered = times.Order().ToList();
            return new WriteTimes(
                name, bytes, texts, ordered.Count, AccuracyScore.Percentile(ordered, 0.50), AccuracyScore.Percentile(ordered, 0.95), ordered[^1]);
        }
    }

    /// <summary>One write, timed to the end of its answer.</summary>
    private static async Task<(double Milliseconds, JsonElement Answer, string Tag)> SendAsync(
        HttpClient client, HttpRequestMessage request, CancellationToken cancellationToken)
    {
        // The body is made before the clock starts.
        await request.Content!.LoadIntoBufferAsync(cancellationToken);
        var watch = Stopwatch.StartNew();
        using var response = await client.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        watch.Stop();
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"{request.Method} answered {(int)response.StatusCode}.");
        return (watch.Elapsed.TotalMilliseconds, JsonDocument.Parse(body).RootElement, response.Headers.ETag!.ToString());
    }

    // ---- The two listings -----------------------------------------------------------------------------

    private static readonly string[] Words =
        ("the a with and in of for two three oak steel green small large old new clean dry light heavy left right front back " +
         "table chair lamp bike frame wheel door shelf drawer handle top side corner summer winter spring kept used made shown " +
         "photo scratch box set pair room garden kitchen street river park pick up works fine well once").Split(' ');

    /// <summary>A listing as people write one: about 600 characters in 14 texts.</summary>
    public static CreateArtifactRequest Usual(int number)
    {
        var random = new Random(number);
        return new CreateArtifactRequest
        {
            Entities =
            [
                new CreateSubjectEntityDto
                {
                    Name = "Oak table " + Sentence(random, 20),
                    Description = Sentence(random, 350),
                    Properties =
                    [
                        new CreatePropertyDto { Name = "color", Type = "text", Value = "dark oak" },
                        new CreatePropertyDto { Name = "length", Type = "text", Value = "6 ft 2 in" },
                        new CreatePropertyDto { Name = "seats", Type = "number", Value = "6" }
                    ],
                    Facts = [Sentence(random, 60), Sentence(random, 60)]
                }
            ],
            Intent = "part with",
            Values = [new CreateValueDto { Amount = 350, Currency = "USD" }],
            Locations = ["Pick up near the river"],
            Category = "goods",
            Location = new CreateLocationDto { City = "Austin", State = "TX", Zip = "78704" }
        };
    }

    /// <summary>50 entities, each with facts of the longest size, until the body is as large as the engine takes.</summary>
    public static CreateArtifactRequest Largest(int number)
    {
        var random = new Random(number);
        var facts = Enumerable.Range(0, 50).Select(_ => new List<string>()).ToList();
        for (var size = 20_000; size < LargestBytes - 4_200; size += 4_080)
            facts[(size / 4_080) % 50].Add(Sentence(random, 4_070));
        return Usual(number) with
        {
            Entities = facts.Select((f, i) => new CreateSubjectEntityDto { Name = $"Item {i}", Description = Sentence(random, 200), Facts = f }).ToList()
        };
    }

    private static string Sentence(Random random, int length)
    {
        var text = new System.Text.StringBuilder(length + 10);
        while (text.Length < length)
            text.Append(Words[random.Next(Words.Length)]).Append(' ');
        return text.ToString(0, length).TrimEnd();
    }
}
