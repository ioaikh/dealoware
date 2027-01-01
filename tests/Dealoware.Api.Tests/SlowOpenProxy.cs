using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace Dealoware.Api.Tests;

/// <summary>
/// A stand-in between the speed counter and the test's PostgreSQL server: each new connection
/// waits <see cref="OpenDelay"/> before it reaches the server, as on a small copy whose database
/// connections are slow to open. A connection already open is passed on at once.
/// </summary>
internal sealed class SlowOpenProxy : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentBag<Task> _connections = [];
    private readonly ConcurrentDictionary<TcpClient, byte> _open = new();
    private readonly string _host;
    private readonly int _port;
    private readonly Task _accepting;
    private long _delayTicks;
    private int _accepted;
    private int _mostAtOnce;

    public SlowOpenProxy(string host, int port)
    {
        _host = host;
        _port = port;
        _listener.Start();
        _accepting = AcceptAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>How long each connection made from now on waits before it reaches the server.</summary>
    public TimeSpan OpenDelay
    {
        get => TimeSpan.FromTicks(Interlocked.Read(ref _delayTicks));
        set => Interlocked.Exchange(ref _delayTicks, value.Ticks);
    }

    /// <summary>
    /// The connections made so far, closed ones included; the driver may make two for one
    /// opening (see <see cref="MostAtOnce"/>).
    /// </summary>
    public int Accepted => Volatile.Read(ref _accepted);

    /// <summary>
    /// The most connections open at the same time so far. Counted at each new one, without those the
    /// counter has closed by then: when an opening fails, the driver closes its connection and, if any
    /// of the opening's time is left, tries once more without GSS encryption (its default is to
    /// prefer it), so one opening can make two connections, never two at once.
    /// </summary>
    public int MostAtOnce => Volatile.Read(ref _mostAtOnce);

    /// <summary>Waits until no connection made so far is open.</summary>
    public async Task NoneOpenAsync()
    {
        for (var i = 0; !_open.IsEmpty; i++)
        {
            Assert.True(i < 600, "The counter's connections did not close.");
            await Task.Delay(50);
        }
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                Interlocked.Increment(ref _accepted);
                _open.TryAdd(client, 0);
                Volatile.Write(ref _mostAtOnce, Math.Max(MostAtOnce, _open.Keys.Count(IsOpen)));
                _connections.Add(PassOnAsync(client, OpenDelay));
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
        {
            // The test ended.
        }
    }

    private async Task PassOnAsync(TcpClient client, TimeSpan delay)
    {
        using var server = new TcpClient { NoDelay = true };
        try
        {
            client.NoDelay = true;
            var near = client.GetStream();
            // What the counter sends while it waits is kept for the server; its end is seen at once.
            var sent = await WaitAsync(near, delay);
            if (sent is null)
                return;
            await server.ConnectAsync(_host, _port, _stop.Token);
            var far = server.GetStream();
            await far.WriteAsync(sent, _stop.Token);
            // Either side's end closes both.
            await Task.WhenAny(near.CopyToAsync(far, _stop.Token), far.CopyToAsync(near, _stop.Token));
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException or ObjectDisposedException)
        {
            // The test ended, or the counter gave the connection up.
        }
        finally
        {
            _open.TryRemove(client, out _);
            client.Dispose();
        }
    }

    /// <summary>What came from <paramref name="near"/> during the delay; null when it was closed.</summary>
    private async Task<byte[]?> WaitAsync(NetworkStream near, TimeSpan delay)
    {
        using var sent = new MemoryStream();
        using var passed = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        passed.CancelAfter(delay);
        var buffer = new byte[4096];
        try
        {
            while (true)
            {
                var read = await near.ReadAsync(buffer, passed.Token);
                if (read == 0)
                    return null;
                sent.Write(buffer, 0, read);
            }
        }
        catch (OperationCanceledException) when (!_stop.IsCancellationRequested)
        {
            return sent.ToArray();
        }
    }

    /// <summary>Asked of the socket itself: the other side's end is there before this side has read it.</summary>
    private static bool IsOpen(TcpClient client)
    {
        try
        {
            return !(client.Client.Poll(0, SelectMode.SelectRead) && client.Client.Available == 0);
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException or NullReferenceException)
        {
            return false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        await _accepting;
        await Task.WhenAll(_connections);
        _stop.Dispose();
    }
}
