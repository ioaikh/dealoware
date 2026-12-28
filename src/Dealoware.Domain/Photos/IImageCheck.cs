namespace Dealoware.Domain.Photos;

/// <summary>
/// T23 (E1.6, task document 3.6): the service that reads a photo. It only reads: what is found means
/// nothing here, and the engine's own rules, the same for any adapter, decide. A call ends on its own
/// within a few seconds and fails only with <see cref="ImageCheckException"/>; an answer that is not
/// understood is a failure, never "nothing found".
/// </summary>
public interface IImageCheck
{
    /// <param name="jpeg">The large re-encoded picture: a JPEG under <see cref="PhotoLimits.LargeBytesLimit"/> bytes.</param>
    Task<ImageCheckResult> CheckAsync(ReadOnlyMemory<byte> jpeg, CancellationToken cancellationToken = default);
}

/// <summary>
/// What the image check read in one picture. It is used in memory and dropped: the text is never
/// stored, logged or shown, so <see cref="ToString"/> gives counts only.
/// </summary>
public sealed class ImageCheckResult(IReadOnlyList<ImageLine> lines, IReadOnlyList<ImageLabel> labels)
{
    /// <summary>
    /// The most words the service reads in a picture. With this many in <see cref="WordCount"/> the
    /// rest of the picture's text is unknown.
    /// </summary>
    public const int MaxWords = 100;

    /// <summary>The lines of text in reading order, with words of every score.</summary>
    public IReadOnlyList<ImageLine> Lines { get; } = lines;

    /// <summary>What the picture seems to show, as the service names it.</summary>
    public IReadOnlyList<ImageLabel> Labels { get; } = labels;

    /// <summary>All words returned, whatever their scores.</summary>
    public int WordCount => Lines.Sum(line => line.Words.Count);

    public override string ToString() => $"{nameof(ImageCheckResult)} ({Lines.Count} lines, {WordCount} words, {Labels.Count} labels)";
}

/// <summary>One line of text in a picture, as the service read it, and its words from left to right.</summary>
public sealed class ImageLine(string text, IReadOnlyList<ImageWord> words)
{
    public string Text { get; } = text;

    public IReadOnlyList<ImageWord> Words { get; } = words;

    public override string ToString() => nameof(ImageLine);
}

/// <summary>One word and how sure the service is of it, from 0 to 100.</summary>
public sealed class ImageWord(string text, double score)
{
    public string Text { get; } = text;

    public double Score { get; } = score;

    public override string ToString() => nameof(ImageWord);
}

/// <summary>
/// One thing the picture seems to show, and how sure the service is, from 0 to 100.
/// <paramref name="ParentName"/> is the label it belongs under, null for one at the top. A picture
/// with a sub-label has its parents in the same answer.
/// </summary>
public sealed record ImageLabel(string Name, string? ParentName, double Score);

/// <summary>What a failed image check means for the photo.</summary>
public enum ImageCheckFault
{
    /// <summary>The service cannot read this picture and never will.</summary>
    Picture,

    /// <summary>Down, slow, over its rate, not understood, or no working credentials: worth another try later.</summary>
    Unavailable
}

/// <summary>
/// An image check that failed. <see cref="Reason"/> is a short code, safe to log. Neither it nor the
/// message holds anything of the picture, the service's answer or a credential.
/// </summary>
public sealed class ImageCheckException(ImageCheckFault fault, string reason)
    : Exception("The image check failed (" + reason + ").")
{
    public ImageCheckFault Fault { get; } = fault;

    public string Reason { get; } = reason;
}
