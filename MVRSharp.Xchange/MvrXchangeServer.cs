using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using MVRSharp.Models;
using MVRSharp.Xchange.Protocol;

namespace MVRSharp.Xchange;

/// <summary>
/// The server of the WebSocket mode. It passes commits and requests between its clients and stores no files. An
/// application that hosts a session takes part in it with an <see cref="MvrXchangeClient"/> of its own.
/// There is no encryption; for <c>wss</c> put a reverse proxy in front of it.
/// </summary>
public sealed class MvrXchangeServer : IAsyncDisposable
{
    private sealed class Connection(WebSocketPeer peer)
    {
        public WebSocketPeer Peer { get; } = peer;
        public MvrStation? Station { get; set; }
    }

    private const int MaxHandshakeSize = 16384;

    private readonly MvrXchangeOptions _options;
    private readonly MvrStation _station;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly List<Connection> _connections = [];
    private readonly List<MvrCommit> _commits = [];

    /// <param name="options">Describes the server as a station.</param>
    /// <param name="port">TCP port; 0 picks a free one, see <see cref="Port"/>.</param>
    /// <param name="address">Local address to listen on; all when omitted.</param>
    public MvrXchangeServer(MvrXchangeOptions options, int port = 0, IPAddress? address = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _station = new MvrStation(options.StationUuid, options.StationName, options.Provider, MvrDocument.CurrentVersion);
        _listener = new TcpListener(address ?? options.ListenAddress, port);
    }

    /// <summary>The port in use once the server is started.</summary>
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>The stations that have joined.</summary>
    public IReadOnlyList<MvrStation> Stations
    {
        get { lock (_connections) return _connections.Select(c => c.Station).OfType<MvrStation>().ToList(); }
    }

    /// <summary>The files available from the connected stations.</summary>
    public IReadOnlyList<MvrCommit> Commits
    {
        get { lock (_connections) return _commits.ToList(); }
    }

    public void Start()
    {
        _listener.Start();
        _ = Task.Run(async () =>
        {
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    var client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
                    _ = Task.Run(() => ServeAsync(client));
                }
                catch (Exception) when (_stop.IsCancellationRequested)
                {
                    return;
                }
                catch (SocketException e)
                {
                    _options.Logger.LogDebug(e, "A connection could not be accepted");
                }
            }
        });
    }

    // ---- Connections ----------------------------------------------------------------------------------------------

    private async Task ServeAsync(TcpClient client)
    {
        using var _ = client;
        Connection? connection = null;
        try
        {
            client.NoDelay = true;
            var stream = client.GetStream();
            if (!await AcceptHandshakeAsync(stream).ConfigureAwait(false)) return;
            using var socket = WebSocket.CreateFromStream(stream, new WebSocketCreationOptions { IsServer = true, KeepAliveInterval = TimeSpan.FromSeconds(30) });
            using var peer = new WebSocketPeer(socket, _options.MaxFileSize, m => HandleAsync(connection!, m), _options.Logger);
            connection = new Connection(peer);
            lock (_connections) _connections.Add(connection);
            await peer.RunAsync(_stop.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
            _options.Logger.LogDebug(e, "The connection of a client failed");
        }
        finally
        {
            if (connection != null)
            {
                Leave(connection);
                lock (_connections) _connections.Remove(connection);
            }
        }
    }

    /// <summary>Answers the HTTP request that opens a WebSocket (RFC 6455, 4.2).</summary>
    private async Task<bool> AcceptHandshakeAsync(NetworkStream stream)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        limit.CancelAfter(_options.Timeout);
        var buffer = new byte[MaxHandshakeSize];
        var length = 0;
        // The client waits for the answer before it sends anything else, so nothing after the header can get lost.
        while (!buffer.AsSpan(0, length).EndsWith("\r\n\r\n"u8))
        {
            var read = length == buffer.Length ? 0 : await stream.ReadAsync(buffer.AsMemory(length), limit.Token).ConfigureAwait(false);
            if (read == 0) return false;
            length += read;
        }

        var lines = Encoding.ASCII.GetString(buffer, 0, length).Split("\r\n");
        var headers = lines.Skip(1).Select(l => l.Split(':', 2)).Where(p => p.Length == 2)
            .GroupBy(p => p[0].Trim(), p => p[1].Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => string.Join(",", g), StringComparer.OrdinalIgnoreCase);
        var isValid = lines[0].StartsWith("GET ", StringComparison.Ordinal) &&
                      headers.GetValueOrDefault("Upgrade", "").Contains("websocket", StringComparison.OrdinalIgnoreCase) &&
                      headers.GetValueOrDefault("Sec-WebSocket-Version") == "13" &&
                      headers.GetValueOrDefault("Sec-WebSocket-Key", "").Length > 0;
        var response = "HTTP/1.1 426 Upgrade Required\r\nUpgrade: websocket\r\nConnection: close\r\nSec-WebSocket-Version: 13\r\nContent-Length: 0\r\n\r\n";
        if (isValid)
        {
            var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(headers["Sec-WebSocket-Key"] + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            response = $"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {accept}\r\n\r\n";
        }

        await stream.WriteAsync(Encoding.ASCII.GetBytes(response), limit.Token).ConfigureAwait(false);
        return isValid;
    }

    // ---- Messages -------------------------------------------------------------------------------------------------

    private async Task<Reply?> HandleAsync(Connection sender, JsonObject message)
    {
        var type = Messages.Type(message);
        try
        {
            if (sender.Station == null && type is (Messages.Commit or Messages.Request or Messages.NewSessionHost))
                return Messages.CreateReply(type, false, "Send MVR_JOIN first.");
            switch (type)
            {
                case Messages.Join:
                    return Join(sender, message);
                case Messages.Leave:
                    Leave(sender);
                    return Messages.CreateReply(type, true);
                case Messages.Commit:
                    if (Messages.ReadCommit(message, sender.Station!.Uuid) is not { } commit) return Messages.CreateReply(type, false, "FileUUID is missing.");
                    commit = commit with { StationUuid = sender.Station.Uuid };
                    Add([commit]);
                    _ = ForwardAsync(sender, Messages.CreateCommit(commit), commit.IsFor);
                    return Messages.CreateReply(type, true);
                case Messages.Request:
                    return await RequestAsync(sender, message).ConfigureAwait(false);
                case Messages.NewSessionHost:
                    _ = ForwardAsync(sender, (JsonObject)message.DeepClone(), _ => true);
                    return Messages.CreateReply(type, true);
                default:
                    return Messages.CreateReply(type, false, "Unknown message type.");
            }
        }
        catch (Exception e)
        {
            _options.Logger.LogWarning(e, "{Type} of a client could not be processed", type);
            return Messages.CreateReply(type, false, e is MvrXchangeException ? e.Message : "Internal error.");
        }
    }

    private JsonObject Join(Connection sender, JsonObject message)
    {
        var station = Messages.ReadStation(message);
        var commits = Messages.ReadCommits(message, station.Uuid).Select(c => c with { StationUuid = station.Uuid }).ToList();
        List<MvrCommit> known;
        lock (_connections)
        {
            sender.Station = station;
            known = _commits.Where(c => c.StationUuid != station.Uuid && c.IsFor(station.Uuid)).ToList();
        }

        // The others learn about the files the new station brings along like about any other commit.
        foreach (var commit in Add(commits)) _ = ForwardAsync(sender, Messages.CreateCommit(commit), commit.IsFor);
        return Messages.CreateJoin(_station, known, isReply: true);
    }

    private List<MvrCommit> Add(IEnumerable<MvrCommit> commits)
    {
        lock (_connections)
        {
            var added = commits.Where(c => _commits.All(k => k.FileUuid != c.FileUuid)).ToList();
            _commits.AddRange(added);
            return added;
        }
    }

    private void Leave(Connection connection)
    {
        lock (_connections)
        {
            if (connection.Station is not { } station) return;
            connection.Station = null;
            // A client that reconnects may be here twice for a moment.
            if (_connections.All(c => c.Station?.Uuid != station.Uuid)) _commits.RemoveAll(c => c.StationUuid == station.Uuid);
        }
    }

    private Task ForwardAsync(Connection sender, JsonObject message, Func<Guid, bool> isReceiver)
    {
        List<Connection> receivers;
        lock (_connections) receivers = _connections.Where(c => c != sender && c.Station != null && isReceiver(c.Station.Uuid)).ToList();
        return Task.WhenAll(receivers.Select(async receiver =>
        {
            try
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                limit.CancelAfter(_options.TransferTimeout); // a file may be on its way to the client
                await receiver.Peer.SendAsync(message, limit.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is WebSocketException or IOException or OperationCanceledException or ObjectDisposedException)
            {
                _options.Logger.LogDebug(e, "{Type} did not reach a client", Messages.Type(message));
            }
        }));
    }

    private async Task<Reply> RequestAsync(Connection sender, JsonObject message)
    {
        var file = Messages.Uuid(message, "FileUUID");
        var stations = Messages.Uuids(message, "FromStationUUID");
        MvrCommit? commit;
        List<Connection> candidates;
        lock (_connections)
        {
            commit = file == null ? null : _commits.Find(c => c.FileUuid == file);
            // The server itself has no files; asking it for the latest means the latest of the session.
            if (file == null && stations.All(s => s == _station.Uuid))
                commit = _commits.FindLast(c => c.StationUuid != sender.Station!.Uuid && c.IsFor(sender.Station.Uuid));
            if (commit != null) stations.Insert(0, commit.StationUuid);
            candidates = stations.Distinct().Select(s => _connections.FindLast(c => c != sender && c.Station?.Uuid == s)).OfType<Connection>().ToList();
        }

        var reason = "The MVR is not available in this session";
        foreach (var candidate in candidates)
        {
            try
            {
                var reply = await candidate.Peer.ExchangeAsync(Messages.CreateRequest(file, candidate.Station?.Uuid), _options.TransferTimeout, _stop.Token, commit?.FileSize ?? 0).ConfigureAwait(false);
                if (reply.File != null) return reply;
                if (reply.Message != null && Messages.Text(reply.Message, "Message") is { Length: > 0 } text) reason = text;
            }
            catch (MvrXchangeException e)
            {
                reason = e.Message;
            }
        }

        return Messages.CreateReply(Messages.Request, false, reason);
    }

    public ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _listener.Stop();
        return default;
    }
}
