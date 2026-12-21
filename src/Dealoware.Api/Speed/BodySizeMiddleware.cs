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
        var limited = new LimitedReadStream(original, MaxBytes);
        context.Request.Body = limited;
        try
        {
            await _next(context);
        }
        catch (Exception ex) when ((limited.Exceeded || IsTooLarge(ex)) && !context.Response.HasStarted)
        {
            // The bound was met while the body was read: however the endpoint's binding reported
            // it (in Development it is wrapped in a 400), the answer is 413.
            context.Response.Clear();
            await WriteTooLargeAsync(context);
            return;
        }
        finally
        {
            context.Request.Body = original;
        }

        // An endpoint whose body binding met the bound answers 413, or 400, with no body: 413 with its body.
        if ((limited.Exceeded || context.Response.StatusCode == StatusCodes.Status413PayloadTooLarge) && !context.Response.HasStarted)
        {
            context.Response.Clear();
            await WriteTooLargeAsync(context);
        }
    }

    private static bool IsTooLarge(Exception? ex)
    {
        for (; ex is not null; ex = ex.InnerException)
        {
            if (ex is BadHttpRequestException { StatusCode: StatusCodes.Status413PayloadTooLarge })
                return true;
        }

        return false;
    }

    private static Task WriteTooLargeAsync(HttpContext context)
    {
        context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
        return context.Response.WriteAsJsonAsync(new { error = TooLarge }, context.RequestAborted);
    }

    /// <summary>
    /// A read-only view of the body that throws 413 once more than the bound is read, and remembers
    /// that the bound was met (also when the server's own limit threw first).
    /// </summary>
    private sealed class LimitedReadStream(Stream inner, long limit) : Stream
    {
        private long _read;

        public bool Exceeded { get; private set; }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => _read;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            try
            {
                return Counted(inner.Read(buffer, offset, count));
            }
            catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
            {
                Exceeded = true;
                throw;
            }
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            try
            {
                return Counted(await inner.ReadAsync(buffer, cancellationToken));
            }
            catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
            {
                Exceeded = true;
                throw;
            }
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        private int Counted(int read)
        {
            _read += read;
            if (_read > limit)
            {
                Exceeded = true;
                throw new BadHttpRequestException(TooLarge, StatusCodes.Status413PayloadTooLarge);
            }

            return read;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
