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
    private readonly string _host;
    private readonly int _port;
    private readonly Task _accepting;
    private long _delayTicks;
    private int _accepted;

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

    /// <summary>The connections made so far.</summary>
    public int Accepted => Volatile.Read(ref _accepted);

    /// <summary>Waits until every connection made so far is closed.</summary>
    public Task AllClosedAsync() => Task.WhenAll(_connections).WaitAsync(TimeSpan.FromSeconds(60));

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                Interlocked.Increment(ref _accepted);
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
        using (client)
        {
            try
            {
                client.NoDelay = true;
                await Task.Delay(delay, _stop.Token);
                await server.ConnectAsync(_host, _port, _stop.Token);
                var near = client.GetStream();
                var far = server.GetStream();
                // Either side's end closes both.
                await Task.WhenAny(near.CopyToAsync(far, _stop.Token), far.CopyToAsync(near, _stop.Token));
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException or ObjectDisposedException)
            {
                // The test ended, or the counter gave the connection up.
            }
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
