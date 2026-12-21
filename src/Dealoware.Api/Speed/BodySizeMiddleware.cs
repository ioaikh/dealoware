using Microsoft.AspNetCore.Http.Features;

namespace Dealoware.Api.Speed;

/// <summary>
/// T18 (task document §2.7, owner's decision 4 (a)): every route takes a body of at most
/// <see cref="MaxBytes"/> bytes, listing create and edit included (Kestrel's own default is
/// 30,000,000). Over it: 413, <c>{"error":"The request body is too large."}</c>, and nothing more is
/// read. A declared length over the bound is refused before the endpoint runs; a body sent without
/// one is cut off as it is read (by Kestrel's limit, and by a counting stream for hosts that have
/// none, such as the test server).
/// </summary>
public sealed class BodySizeMiddleware
{
    public const long MaxBytes = 1_048_576;

    public const string TooLarge = "The request body is too large.";

    private readonly RequestDelegate _next;

    public BodySizeMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (context.Request.ContentLength is > MaxBytes)
        {
            await WriteTooLargeAsync(context);
            return;
        }

        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } feature
            && (feature.MaxRequestBodySize is null || feature.MaxRequestBodySize > MaxBytes))
        {
            feature.MaxRequestBodySize = MaxBytes;
        }

        var original = context.Request.Body;
        context.Request.Body = new LimitedReadStream(original, MaxBytes);
        try
        {
            await _next(context);
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge && !context.Response.HasStarted)
        {
            context.Response.Clear();
            await WriteTooLargeAsync(context);
            return;
        }
        finally
        {
            context.Request.Body = original;
        }

        // An endpoint whose body binding met the bound answers 413 with no body: give it the body.
        if (context.Response.StatusCode == StatusCodes.Status413PayloadTooLarge && !context.Response.HasStarted)
            await WriteTooLargeAsync(context);
    }

    private static Task WriteTooLargeAsync(HttpContext context)
    {
        context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
        return context.Response.WriteAsJsonAsync(new { error = TooLarge }, context.RequestAborted);
    }

    /// <summary>A read-only view of the body that throws 413 once more than the bound is read.</summary>
    private sealed class LimitedReadStream(Stream inner, long limit) : Stream
    {
        private long _read;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => _read;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Counted(inner.Read(buffer, offset, count));

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            => Counted(await inner.ReadAsync(buffer, cancellationToken));

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => Counted(await inner.ReadAsync(buffer.AsMemory(offset, count), cancellationToken));

        private int Counted(int read)
        {
            _read += read;
            if (_read > limit)
                throw new BadHttpRequestException(TooLarge, StatusCodes.Status413PayloadTooLarge);
            return read;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
