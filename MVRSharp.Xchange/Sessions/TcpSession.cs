using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using MVRSharp.Xchange.Discovery;
using MVRSharp.Xchange.Protocol;

namespace MVRSharp.Xchange.Sessions;

/// <summary>
/// TCP mode: stations find each other by mDNS and talk directly. Every message uses its own connection, as other
/// implementations close the connection after their reply.
/// </summary>
internal sealed class TcpSession : Session
{
    private sealed class Peer(IPEndPoint endPoint)
    {
        public IPEndPoint EndPoint { get; } = endPoint;
        public Guid? Uuid { get; set; }
        public bool IsJoined { get; set; }
        public bool IsJoining { get; set; }

        /// <summary>The station left the group but still announces itself. It has to come back by itself.</summary>
        public bool HasLeft { get; set; }
    }

    private static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan BrowseInterval = TimeSpan.FromSeconds(30);

    private readonly string _group;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly Dictionary<IPEndPoint, Peer> _peers = [];
    private readonly HashSet<Guid> _joinedUs = [];
    private IServiceDiscovery? _discovery;

    public TcpSession(ISessionOwner owner, string group) : base(owner)
    {
        _group = group;
        _listener = new TcpListener(Options.ListenAddress, 0);
    }

    public string Group => _group;

    public override bool IsConnected => !_stop.IsCancellationRequested;

    /// <summary>Checks a group name: it becomes a part of a DNS name.</summary>
    public static string ValidateGroup(string group)
    {
        if (string.IsNullOrWhiteSpace(group) || group.Contains('.') || group.Any(char.IsControl) || Encoding.UTF8.GetByteCount(group) > 50)
            throw new ArgumentException("A group name must have 1 to 50 bytes and must not contain dots.", nameof(group));
        return group.Trim();
    }

    public override Task StartAsync(CancellationToken cancellation)
    {
        _discovery = Options.CreateDiscovery();
        _discovery.Found += OnFound;
        _discovery.Lost += OnLost;
        _listener.Start();
        _ = Task.Run(AcceptAsync, CancellationToken.None);

        // Several stations share the group name, so something unique goes in front of it. The part after the dot is what counts.
        var instance = $"{Options.StationUuid.ToString("N")[..8]}.{_group}";
        var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _discovery.Advertise(new DiscoveredStation(instance, Options.StationName, Options.StationUuid, new IPEndPoint(Options.ListenAddress, port)));
        _ = Task.Run(BrowseAsync, CancellationToken.None);
        return Task.CompletedTask;
    }

    /// <summary>Waits until at least one other station was joined.</summary>
    public async Task<bool> WaitForStationAsync(TimeSpan timeout, CancellationToken cancellation)
    {
        for (var end = DateTime.UtcNow + timeout; DateTime.UtcNow < end; await Task.Delay(50, cancellation).ConfigureAwait(false))
        {
            lock (_peers)
                if (_joinedUs.Count > 0 || _peers.Values.Any(p => p.IsJoined)) return true;
        }

        return false;
    }

    // ---- Discovery ------------------------------------------------------------------------------------------------

    private async Task BrowseAsync()
    {
        try
        {
            for (var delay = TimeSpan.FromSeconds(1);; delay = delay * 2 < BrowseInterval ? delay * 2 : BrowseInterval)
            {
                _discovery!.Browse();
                foreach (var peer in Peers()) TryJoin(peer); // those that could not be reached before
                await Task.Delay(delay, _stop.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void OnFound(DiscoveredStation station)
    {
        if (station.StationUuid == Options.StationUuid || !string.Equals(station.Group, _group, StringComparison.OrdinalIgnoreCase)) return;
        Peer? peer;
        lock (_peers)
        {
            if (_peers.TryGetValue(station.EndPoint, out peer)) return;
            // A restarted station has a new port.
            foreach (var old in _peers.Values.Where(p => p.Uuid != null && p.Uuid == station.StationUuid).ToList()) _peers.Remove(old.EndPoint);
            _peers[station.EndPoint] = peer = new Peer(station.EndPoint)
            {
                Uuid = station.StationUuid,
                IsJoined = station.StationUuid is { } uuid && _joinedUs.Contains(uuid)
            };
        }

        TryJoin(peer);
    }

    private void OnLost(DiscoveredStation station)
    {
        Peer? peer;
        lock (_peers)
        {
            if (!_peers.Remove(station.EndPoint, out peer)) return;
            if (peer.Uuid is not { } uuid || _peers.Values.Any(p => p.Uuid == uuid)) return;
            _joinedUs.Remove(uuid);
        }

        Owner.OnLeft(this, peer.Uuid.Value);
    }

    private List<Peer> Peers(bool joinedOnly = false)
    {
        lock (_peers) return _peers.Values.Where(p => p.IsJoined || !joinedOnly).ToList();
    }

    private void TryJoin(Peer peer)
    {
        lock (_peers)
        {
            if (peer.IsJoined || peer.IsJoining || peer.HasLeft || _stop.IsCancellationRequested) return;
            peer.IsJoining = true;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                var (station, commits) = ReadJoinReply(await ExchangeAsync(peer, Owner.CreateJoin(isReply: false), Options.Timeout, _stop.Token).ConfigureAwait(false));
                if (station.Uuid == Options.StationUuid) return;
                lock (_peers)
                {
                    peer.Uuid = station.Uuid;
                    peer.IsJoined = true;
                }

                Owner.OnJoined(this, station, commits);
            }
            catch (Exception e) when (e is MvrXchangeException or OperationCanceledException)
            {
                Options.Logger.LogDebug(e, "Cannot join the station at {EndPoint}", peer.EndPoint);
            }
            finally
            {
                lock (_peers) peer.IsJoining = false;
            }
        });
    }

    public override void OnStationJoined(Guid station)
    {
        lock (_peers)
        {
            _joinedUs.Add(station);
            foreach (var peer in _peers.Values.Where(p => p.Uuid == station)) (peer.IsJoined, peer.HasLeft) = (true, false);
        }
    }

    public override void OnStationLeft(Guid station)
    {
        lock (_peers)
        {
            _joinedUs.Remove(station);
            foreach (var peer in _peers.Values.Where(p => p.Uuid == station)) (peer.IsJoined, peer.HasLeft) = (false, true);
        }
    }

    // ---- Sending --------------------------------------------------------------------------------------------------

    private async Task<Reply> ExchangeAsync(Peer peer, JsonObject message, TimeSpan timeout, CancellationToken cancellation)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation, _stop.Token);
        limit.CancelAfter(Options.Timeout);
        try
        {
            using var client = new TcpClient(peer.EndPoint.AddressFamily) { NoDelay = true };
            await client.ConnectAsync(peer.EndPoint, limit.Token).ConfigureAwait(false);
            var stream = client.GetStream();
            await Package.WriteAsync(stream, message, limit.Token).ConfigureAwait(false);
            limit.CancelAfter(timeout);
            return await Package.ReadAsync(stream, Options.MaxFileSize, limit.Token).ConfigureAwait(false)
                   ?? throw new MvrXchangeException("The station closed the connection without an answer.");
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            throw new MvrXchangeException($"The station at {peer.EndPoint} did not answer in time.");
        }
        catch (Exception e) when (e is SocketException or IOException)
        {
            throw new MvrXchangeException($"The station at {peer.EndPoint} cannot be reached: {e.Message}", e);
        }
    }

    public override Task CommitAsync(MvrCommit commit, CancellationToken cancellation) =>
        // A station that is not reachable now gets the commit when it is joined again.
        SendToAllAsync(Messages.CreateCommit(commit), p => p.Uuid is { } uuid ? commit.IsFor(uuid) : commit.ForStations.Count == 0, cancellation, rejoin: true);

    public override Task AnnounceNewHostAsync(JsonObject message, CancellationToken cancellation) => SendToAllAsync(message, _ => true, cancellation);

    private Task SendToAllAsync(JsonObject message, Func<Peer, bool> isReceiver, CancellationToken cancellation, bool rejoin = false) =>
        Task.WhenAll(Peers(joinedOnly: true).Where(isReceiver).Select(async peer =>
        {
            try
            {
                var reply = await ExchangeAsync(peer, message, Options.Timeout, cancellation).ConfigureAwait(false);
                if (reply.Message is { } answer && !Messages.IsOk(answer))
                    Options.Logger.LogWarning("The station at {EndPoint} refused {Type}: {Reason}", peer.EndPoint, Messages.Type(message), Messages.Text(answer, "Message"));
            }
            catch (MvrXchangeException e)
            {
                Options.Logger.LogWarning(e, "{Type} did not reach the station at {EndPoint}", Messages.Type(message), peer.EndPoint);
                if (rejoin)
                    lock (_peers) peer.IsJoined = false;
            }
        }));

    public override async Task<byte[]> RequestAsync(Guid? file, Guid? station, long expectedSize, CancellationToken cancellation)
    {
        // The owner first, then everyone else: another station may have fetched the file already.
        var peers = Peers(joinedOnly: true).OrderByDescending(p => p.Uuid == station).ToList();
        if (file == null) peers.RemoveAll(p => p.Uuid != station);
        MvrXchangeException? failure = null;
        foreach (var peer in peers)
        {
            try
            {
                return GetFile(await ExchangeAsync(peer, Messages.CreateRequest(file, peer.Uuid), Options.TransferTimeout, cancellation).ConfigureAwait(false));
            }
            catch (MvrXchangeException e)
            {
                failure ??= e;
            }
        }

        throw failure ?? new MvrXchangeException("The station is not in the session.");
    }

    public override async Task LeaveAsync()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            await SendToAllAsync(Messages.CreateLeave(Options.StationUuid), _ => true, limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Stations that do not react notice by mDNS.
        }
    }

    // ---- Receiving ------------------------------------------------------------------------------------------------

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
                _ = Task.Run(() => ServeAsync(client), CancellationToken.None);
            }
            catch (Exception) when (_stop.IsCancellationRequested)
            {
                return;
            }
            catch (SocketException e)
            {
                Options.Logger.LogDebug(e, "A connection could not be accepted");
            }
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using var _ = client;
        try
        {
            client.NoDelay = true;
            var remote = ((IPEndPoint)client.Client.RemoteEndPoint!).Address;
            if (remote.IsIPv4MappedToIPv6) remote = remote.MapToIPv4();
            var stream = client.GetStream();
            while (true)
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                limit.CancelAfter(IdleTimeout);
                if (await Package.ReadAsync(stream, 0, limit.Token).ConfigureAwait(false) is not { Message: { } message }) return;
                var isTrusted = Peers(joinedOnly: true).Any(p => p.EndPoint.Address.Equals(remote));
                if (await Owner.HandleAsync(this, message, isTrusted).ConfigureAwait(false) is not { } reply) continue;
                limit.CancelAfter(Options.TransferTimeout);
                await Package.WriteAsync(stream, reply, limit.Token).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is MvrXchangeException or IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
            Options.Logger.LogDebug(e, "A connection of another station failed");
        }
        catch (Exception e)
        {
            Options.Logger.LogError(e, "A message of another station could not be processed");
        }
    }

    public override ValueTask DisposeAsync()
    {
        if (!_stop.IsCancellationRequested)
        {
            _stop.Cancel();
            _listener.Stop();
            _discovery?.Dispose();
        }

        return default;
    }
}
