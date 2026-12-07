using System.Net;
using System.Net.Sockets;

namespace PathDial.Windows;

internal sealed class LocalRelay : IAsyncDisposable
{
    private readonly TcpListener listener;
    private readonly CancellationTokenSource lifetime = new();
    private readonly Task loop;
    private readonly HashSet<Task> workers = new();
    private readonly Func<TcpClient, IPEndPoint, CancellationToken, Task> serve;

    internal LocalRelay(IPAddress address, Func<TcpClient, IPEndPoint, CancellationToken, Task> serve)
    {
        this.serve = serve;
        listener = new TcpListener(address, 0) { ExclusiveAddressUse = true };
        if (address.AddressFamily == AddressFamily.InterNetworkV6) listener.Server.DualMode = false;
        listener.Start(128);
        EndPoint = (IPEndPoint)listener.LocalEndpoint;
        loop = RunAsync();
    }

    internal IPEndPoint EndPoint { get; }

    private async Task RunAsync()
    {
        var cancellation = lifetime.Token;
        try
        {
            while (true)
            {
                var client = await listener.AcceptTcpClientAsync(cancellation);
                workers.RemoveWhere(task => task.IsCompleted);
                if (workers.Count >= 256) { client.Dispose(); continue; }
                workers.Add(ServeAsync(client, cancellation));
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        finally { await Task.WhenAll(workers); }
    }

    private async Task ServeAsync(TcpClient client, CancellationToken cancellation)
    {
        using (client)
        {
            try { await serve(client, EndPoint, cancellation); }
            catch (Exception error) when (error is SocketException or IOException or OperationCanceledException or ObjectDisposedException) { }
        }
    }

    internal static async Task PipeAsync(TcpClient client, TcpClient upstream, Func<bool> online, CancellationToken cancellation)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        var left = CopyAsync(client, upstream, linked.Token);
        var right = CopyAsync(upstream, client, linked.Token);
        var both = Task.WhenAll(left, right);
        try
        {
            while (!both.IsCompleted && online())
            {
                await Task.WhenAny(both, Task.Delay(250, cancellation));
                if (left.IsFaulted || right.IsFaulted) break;
            }
        }
        finally { await linked.CancelAsync(); }
        await both;
    }

    private static async Task CopyAsync(TcpClient from, TcpClient to, CancellationToken cancellation)
    {
        await from.GetStream().CopyToAsync(to.GetStream(), cancellation);
        to.Client.Shutdown(SocketShutdown.Send);
    }

    public async ValueTask DisposeAsync()
    {
        await lifetime.CancelAsync();
        try { await loop; }
        finally { listener.Stop(); lifetime.Dispose(); }
    }
}
