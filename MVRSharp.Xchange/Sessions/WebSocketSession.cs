using System.Net.WebSockets;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using MVRSharp.Xchange.Protocol;

namespace MVRSharp.Xchange.Sessions;

/// <summary>WebSocket mode: one connection to a server that passes everything on. Reconnects when the connection is lost.</summary>
internal sealed class WebSocketSession(ISessionOwner owner, Uri url) : Session(owner)
{
    private static readonly TimeSpan ReconnectDelay = TimeSpan.FromSeconds(5);

    private readonly CancellationTokenSource _stop = new();
    private volatile WebSocketPeer? _peer;
    private Guid? _server;

    public Uri Url => url;

    public override bool IsConnected => _peer != null;

    public override async Task StartAsync(CancellationToken cancellation)
    {
        var connection = await ConnectAsync(cancellation).ConfigureAwait(false);
        _ = Task.Run(() => KeepConnectedAsync(connection), CancellationToken.None);
    }

    /// <summary>Connects and joins. Returns the task that ends with the connection.</summary>
    private async Task<Task> ConnectAsync(CancellationToken cancellation)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation, _stop.Token);
        limit.CancelAfter(Options.Timeout);
        var socket = new ClientWebSocket();
        try
        {
            await socket.ConnectAsync(url, limit.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException && !cancellation.IsCancellationRequested)
        {
            socket.Dispose();
            throw new MvrXchangeException($"The server {url} cannot be reached: {e.Message}", e);
        }
        catch
        {
            socket.Dispose();
            throw;
        }

        var peer = new WebSocketPeer(socket, Options.MaxFileSize, m => Owner.HandleAsync(this, m, isTrusted: true), Options.Logger);
        var running = peer.RunAsync(_stop.Token);
        try
        {
            var (station, commits) = ReadJoinReply(await peer.ExchangeAsync(Owner.CreateJoin(isReply: false), Options.Timeout, cancellation).ConfigureAwait(false));
            _server = station.Uuid;
            _peer = peer;
            Owner.OnJoined(this, station, commits);
            return running;
        }
        catch
        {
            peer.Dispose();
            throw;
        }
    }

    private async Task KeepConnectedAsync(Task connection)
    {
        while (true)
        {
            await connection.ConfigureAwait(false);
            _peer?.Dispose();
            _peer = null;
            if (_server is { } server) Owner.OnLeft(this, server);
            while (true)
            {
                try
                {
                    await Task.Delay(ReconnectDelay, _stop.Token).ConfigureAwait(false);
                    connection = await ConnectAsync(_stop.Token).ConfigureAwait(false);
                    break;
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (MvrXchangeException e)
                {
                    if (_stop.IsCancellationRequested) return;
                    Options.Logger.LogDebug(e, "Reconnecting to {Url} failed", url);
                }
            }
        }
    }

    private WebSocketPeer Peer => _peer ?? throw new MvrXchangeException("There is no connection to the server.");

    public override async Task CommitAsync(MvrCommit commit, CancellationToken cancellation)
    {
        if (_peer is not { } peer) return; // it is part of the join when the connection is back
        await ExpectOkAsync(peer, Messages.CreateCommit(commit), cancellation).ConfigureAwait(false);
    }

    public override async Task<byte[]> RequestAsync(Guid? file, Guid? station, long expectedSize, CancellationToken cancellation) =>
        GetFile(await Peer.ExchangeAsync(Messages.CreateRequest(file, station), Options.TransferTimeout, cancellation, expectedSize).ConfigureAwait(false));

    public override Task AnnounceNewHostAsync(JsonObject message, CancellationToken cancellation) => ExpectOkAsync(Peer, message, cancellation);

    private async Task ExpectOkAsync(WebSocketPeer peer, JsonObject message, CancellationToken cancellation)
    {
        var reply = await peer.ExchangeAsync(message, Options.Timeout, cancellation).ConfigureAwait(false);
        if (reply.Message is { } answer && !Messages.IsOk(answer))
            throw new MvrXchangeException($"The server refused {Messages.Type(message)}: {Messages.Text(answer, "Message")}");
    }

    public override async Task LeaveAsync()
    {
        try
        {
            if (_peer is { } peer) await peer.ExchangeAsync(Messages.CreateLeave(Options.StationUuid), TimeSpan.FromSeconds(2), CancellationToken.None).ConfigureAwait(false);
        }
        catch (MvrXchangeException)
        {
            // Closing the connection has the same effect.
        }
    }

    public override ValueTask DisposeAsync()
    {
        _stop.Cancel();
        return default;
    }
}
