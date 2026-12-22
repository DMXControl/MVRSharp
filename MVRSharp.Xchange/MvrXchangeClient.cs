using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using MVRSharp.Models;
using MVRSharp.Xchange.Discovery;
using MVRSharp.Xchange.Protocol;
using MVRSharp.Xchange.Sessions;

namespace MVRSharp.Xchange;

/// <summary>
/// Takes part in an MVR-xchange session: announces own MVR files, learns about those of others and fetches them. Either
/// joins a group in the local network (<see cref="JoinGroupAsync"/>) or connects to a server (<see cref="ConnectAsync"/>).
/// Events are raised on background threads. The protocol has neither encryption nor authentication: everyone in the
/// network can join a group and read the files.
/// </summary>
public sealed class MvrXchangeClient : IAsyncDisposable, ISessionOwner
{
    private readonly SemaphoreSlim _transition = new(1, 1);
    private readonly object _sync = new();
    // Together with the session they are known from: while the session moves, there are two.
    private readonly Dictionary<Guid, (MvrStation Station, Session Session)> _stations = [];
    private readonly List<(MvrCommit Commit, Session Session)> _commits = [];
    private readonly List<(MvrCommit Commit, byte[] Content)> _own = [];
    private volatile Session? _session;

    public MvrXchangeOptions Options { get; }

    /// <summary>The own station as others see it.</summary>
    public MvrStation Station { get; }

    public MvrXchangeClient(MvrXchangeOptions options)
    {
        Options = options ?? throw new ArgumentNullException(nameof(options));
        if (options.StationUuid == Guid.Empty) throw new ArgumentException("The station needs a UUID.", nameof(options));
        Station = new MvrStation(options.StationUuid, options.StationName, options.Provider, MvrDocument.CurrentVersion);
    }

    // ---- State ----------------------------------------------------------------------------------------------------

    /// <summary>
    /// Creates the current state of the project when another station asks for the latest file. The result is announced to
    /// all stations as a new commit. Without it, the last own commit is sent.
    /// </summary>
    public Func<CancellationToken, Task<MvrArchive>>? CurrentSceneProvider { get; set; }

    /// <summary>
    /// Decides whether to follow when the session moves to another group (<c>string</c>) or server (<c>Uri</c>). Without it,
    /// the client follows. Only stations of the session can move it.
    /// </summary>
    public Func<string?, Uri?, bool>? AcceptSessionMove { get; set; }

    /// <summary>The group in TCP mode, otherwise <c>null</c>.</summary>
    public string? Group => (_session as TcpSession)?.Group;

    /// <summary>The server in WebSocket mode, otherwise <c>null</c>.</summary>
    public Uri? ServerUrl => (_session as WebSocketSession)?.Url;

    /// <summary>True while in a group or connected to a server. A lost server connection is restored automatically.</summary>
    public bool IsConnected => _session?.IsConnected == true;

    /// <summary>The other stations. In WebSocket mode this is the server, as it does not report its clients.</summary>
    public IReadOnlyList<MvrStation> Stations
    {
        get { lock (_sync) return _stations.Values.Select(s => s.Station).ToList(); }
    }

    /// <summary>Files other stations have announced, in the order they became known.</summary>
    public IReadOnlyList<MvrCommit> Commits
    {
        get { lock (_sync) return _commits.Select(c => c.Commit).ToList(); }
    }

    /// <summary>The own files that others can fetch.</summary>
    public IReadOnlyList<MvrCommit> OwnCommits
    {
        get { lock (_sync) return _own.Select(o => o.Commit).ToList(); }
    }

    public event EventHandler<MvrStation>? StationJoined;
    public event EventHandler<MvrStation>? StationLeft;

    /// <summary>Another station has a new file. Also raised for the files a station already had when it was joined.</summary>
    public event EventHandler<MvrCommit>? CommitReceived;

    /// <summary>The session was moved to another group or server by another station.</summary>
    public event EventHandler? SessionMoved;

    // ---- Joining --------------------------------------------------------------------------------------------------

    /// <summary>
    /// Joins a group in the local network, or creates it when nobody else is in it. Other stations are joined as soon as they are found.
    /// </summary>
    public Task JoinGroupAsync(string group, CancellationToken cancellation = default) =>
        SwitchAsync(new TcpSession(this, TcpSession.ValidateGroup(group)), cancellation);

    /// <summary>Connects to an MVR-xchange server.</summary>
    /// <param name="url">Address with the scheme <c>ws</c> or <c>wss</c>.</param>
    /// <exception cref="MvrXchangeException">The server cannot be reached or refuses.</exception>
    public Task ConnectAsync(Uri url, CancellationToken cancellation = default) =>
        SwitchAsync(new WebSocketSession(this, ValidateUrl(url)), cancellation);

    private static Uri ValidateUrl(Uri url) =>
        url is { IsAbsoluteUri: true, Scheme: "ws" or "wss" } ? url : throw new ArgumentException("The address must start with ws:// or wss://.", nameof(url));

    private async Task SwitchAsync(Session session, CancellationToken cancellation)
    {
        await _transition.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            await EndAsync().ConfigureAwait(false);
            _session = session;
            try
            {
                await session.StartAsync(cancellation).ConfigureAwait(false);
            }
            catch
            {
                _session = null;
                await session.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            _transition.Release();
        }
    }

    /// <summary>Leaves the session. The own commits are kept for the next one.</summary>
    public async Task LeaveAsync()
    {
        await _transition.WaitAsync().ConfigureAwait(false);
        try
        {
            await EndAsync().ConfigureAwait(false);
        }
        finally
        {
            _transition.Release();
        }
    }

    private async Task EndAsync()
    {
        if (_session is not { } session) return;
        await session.LeaveAsync().ConfigureAwait(false);
        _session = null;
        await session.DisposeAsync().ConfigureAwait(false);
        Forget(session);
    }

    /// <summary>Removes the stations and commits known from a session that ended.</summary>
    private void Forget(Session session)
    {
        List<MvrStation> left;
        lock (_sync)
        {
            left = _stations.Values.Where(s => s.Session == session).Select(s => s.Station).ToList();
            foreach (var station in left) _stations.Remove(station.Uuid);
            _commits.RemoveAll(c => c.Session == session);
        }

        foreach (var station in left) Raise(StationLeft, station);
    }

    private Session RequireSession() => _session ?? throw new InvalidOperationException("The client is not in a session.");

    // ---- Files ----------------------------------------------------------------------------------------------------

    /// <summary>
    /// Offers an MVR to the other stations. They are only informed; whoever wants the file fetches it, so this station has
    /// to stay in the session. Without a session, the file is offered as soon as one is joined.
    /// </summary>
    /// <param name="archive">The MVR. Later changes to it do not affect the commit.</param>
    /// <param name="comment">What was changed.</param>
    /// <param name="fileName">Suggested file name.</param>
    /// <param name="forStations">The stations to inform; everyone when omitted.</param>
    /// <param name="cancellation">Cancels informing the others.</param>
    public Task<MvrCommit> CommitAsync(MvrArchive archive, string comment = "", string fileName = "", IEnumerable<Guid>? forStations = null,
        CancellationToken cancellation = default) =>
        CommitAsync(archive.ToArray(), MvrDocument.CurrentVersion, comment, fileName, forStations, cancellation);

    /// <summary>Offers an existing <c>.mvr</c> file, byte for byte. See <see cref="CommitAsync(MvrArchive, string, string, IEnumerable{Guid}, CancellationToken)"/>.</summary>
    /// <param name="mvr">Content of the file.</param>
    /// <param name="version">MVR version of the file.</param>
    /// <param name="comment">What was changed.</param>
    /// <param name="fileName">Suggested file name.</param>
    /// <param name="forStations">The stations to inform; everyone when omitted.</param>
    /// <param name="cancellation">Cancels informing the others.</param>
    public async Task<MvrCommit> CommitAsync(byte[] mvr, Version version, string comment = "", string fileName = "", IEnumerable<Guid>? forStations = null,
        CancellationToken cancellation = default)
    {
        var commit = Store(mvr, version, comment, fileName, forStations);
        if (_session is { } session) await session.CommitAsync(commit, cancellation).ConfigureAwait(false);
        return commit;
    }

    private MvrCommit Store(byte[] mvr, Version version, string comment, string fileName, IEnumerable<Guid>? forStations)
    {
        var commit = new MvrCommit
        {
            FileUuid = Guid.NewGuid(),
            StationUuid = Station.Uuid,
            FileSize = mvr.Length,
            Version = version,
            Comment = comment,
            FileName = fileName,
            ForStations = forStations?.ToList() ?? []
        };
        lock (_sync)
        {
            _own.Add((commit, mvr));
            if (_own.Count > Math.Max(Options.MaxOwnCommits, 1)) _own.RemoveAt(0);
        }

        return commit;
    }

    /// <summary>Fetches the file of a commit as it is, e.g. to store it.</summary>
    /// <exception cref="MvrXchangeException">The file is not available any more or the transfer failed.</exception>
    public Task<byte[]> DownloadFileAsync(MvrCommit commit, CancellationToken cancellation = default) =>
        RequireSession().RequestAsync(commit.FileUuid, commit.StationUuid, commit.FileSize, cancellation);

    /// <summary>Fetches and imports the file of a commit.</summary>
    /// <exception cref="MvrXchangeException">The file is not available any more or the transfer failed.</exception>
    /// <exception cref="Serialization.MvrReadException">The file is not a readable MVR.</exception>
    public async Task<MvrArchiveReadResult> DownloadAsync(MvrCommit commit, CancellationToken cancellation = default) =>
        Load(await DownloadFileAsync(commit, cancellation).ConfigureAwait(false));

    /// <summary>Fetches and imports the current state of a station's project.</summary>
    /// <exception cref="MvrXchangeException">The station has no file or the transfer failed.</exception>
    /// <exception cref="Serialization.MvrReadException">The file is not a readable MVR.</exception>
    public async Task<MvrArchiveReadResult> DownloadLatestAsync(MvrStation station, CancellationToken cancellation = default) =>
        Load(await RequireSession().RequestAsync(null, station.Uuid, 0, cancellation).ConfigureAwait(false));

    private static MvrArchiveReadResult Load(byte[] content)
    {
        using var stream = new MemoryStream(content, writable: false);
        return MvrArchive.Load(stream);
    }

    // ---- Moving the session ---------------------------------------------------------------------------------------

    /// <summary>Moves all stations of the session, including this one, to another group in the local network.</summary>
    public Task MoveToGroupAsync(string group, CancellationToken cancellation = default)
    {
        var next = new TcpSession(this, TcpSession.ValidateGroup(group));
        return MoveAsync(next, Messages.CreateNewSessionHost($"{next.Group}.{MdnsDiscovery.ServiceType}.", ""), cancellation);
    }

    /// <summary>Moves all stations of the session, including this one, to a server.</summary>
    public Task MoveToServerAsync(Uri url, CancellationToken cancellation = default) =>
        MoveAsync(new WebSocketSession(this, ValidateUrl(url)), Messages.CreateNewSessionHost("", url.ToString()), cancellation);

    private async Task MoveAsync(Session next, JsonObject message, CancellationToken cancellation)
    {
        await _transition.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            var old = RequireSession();
            // The new session comes first: the others only follow when they find someone there.
            await next.StartAsync(cancellation).ConfigureAwait(false);
            await old.AnnounceNewHostAsync(message, cancellation).ConfigureAwait(false);
            Replace(old, next);
        }
        catch
        {
            if (_session != next) await next.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        finally
        {
            _transition.Release();
        }
    }

    private void Replace(Session old, Session next)
    {
        _session = next;
        Forget(old);
        // Give the last answers on the old session time to be sent.
        _ = Task.Delay(TimeSpan.FromSeconds(2)).ContinueWith(_ => old.DisposeAsync().AsTask(), TaskScheduler.Default);
    }

    private async Task<JsonObject> FollowAsync(Session current, JsonObject message, bool isTrusted)
    {
        JsonObject Refuse(string reason) => Messages.CreateReply(Messages.NewSessionHost, false, reason);

        var (name, address) = (Messages.Text(message, "ServiceName").Trim(), Messages.Text(message, "ServiceURL").Trim());
        if (name.Length > 0 == address.Length > 0) return Refuse("Exactly one of ServiceName and ServiceURL must be set.");
        if (!isTrusted) return Refuse("Only stations of the session can move it.");

        string? group = null;
        Uri? url = null;
        Session next;
        try
        {
            if (address.Length > 0)
            {
                url = Uri.TryCreate(address, UriKind.Absolute, out var parsed) ? ValidateUrl(parsed) : throw new ArgumentException("The address is not valid.");
                next = new WebSocketSession(this, url);
            }
            else
            {
                var end = name.IndexOf("." + MdnsDiscovery.ServiceType, StringComparison.OrdinalIgnoreCase);
                group = TcpSession.ValidateGroup(end < 0 ? name : name[..end]);
                next = new TcpSession(this, group);
            }
        }
        catch (ArgumentException e)
        {
            return Refuse(e.Message);
        }

        if (AcceptSessionMove?.Invoke(group, url) == false) return Refuse("The user did not agree.");

        // Another move, or the user leaving, takes precedence. Waiting here could block both stations.
        if (!await _transition.WaitAsync(0).ConfigureAwait(false)) return Refuse("The session is changing already.");
        try
        {
            if (_session != current) return Refuse("The session is changing already.");
            await next.StartAsync(CancellationToken.None).ConfigureAwait(false);
            if (next is TcpSession tcp && !await tcp.WaitForStationAsync(Options.Timeout * 0.8, CancellationToken.None).ConfigureAwait(false))
                throw new MvrXchangeException("Nobody was found in the group.");
            Replace(current, next);
        }
        catch (Exception e) when (e is MvrXchangeException or System.Net.Sockets.SocketException)
        {
            await next.DisposeAsync().ConfigureAwait(false);
            return Refuse(e.Message);
        }
        finally
        {
            _transition.Release();
        }

        Raise(SessionMoved, EventArgs.Empty);
        return Messages.CreateReply(Messages.NewSessionHost, true);
    }

    private void Raise(EventHandler? handler, EventArgs args)
    {
        try
        {
            handler?.Invoke(this, args);
        }
        catch (Exception e)
        {
            Options.Logger.LogError(e, "An event handler failed");
        }
    }

    // ---- Messages of others ---------------------------------------------------------------------------------------

    JsonObject ISessionOwner.CreateJoin(bool isReply) => Messages.CreateJoin(Station, OwnCommits, isReply);

    void ISessionOwner.OnJoined(Session session, MvrStation station, IEnumerable<MvrCommit> commits) => AddStation(session, station, commits);

    void ISessionOwner.OnLeft(Session session, Guid station)
    {
        // During a move there are two sessions; losing a station in the old one means nothing.
        if (session != _session) return;
        if (session is WebSocketSession) Forget(session);
        else RemoveStation(station);
    }

    async Task<Reply?> ISessionOwner.HandleAsync(Session session, JsonObject message, bool isTrusted)
    {
        var type = Messages.Type(message);
        try
        {
            switch (type)
            {
                case Messages.Join:
                    var station = Messages.ReadStation(message);
                    session.OnStationJoined(station.Uuid);
                    AddStation(session, station, Messages.ReadCommits(message, station.Uuid));
                    return Messages.CreateJoin(Station, OwnCommits, isReply: true);
                case Messages.Leave:
                    if ((Messages.Uuid(message, "FromStationUUID") ?? Messages.Uuid(message, "StationUUID")) is { } leaving)
                    {
                        session.OnStationLeft(leaving);
                        RemoveStation(leaving);
                    }

                    return Messages.CreateReply(type, true);
                case Messages.Commit:
                    if (Messages.ReadCommit(message, null) is not { } commit) return Messages.CreateReply(type, false, "FileUUID or StationUUID is missing.");
                    AddCommits(session, [commit]);
                    return Messages.CreateReply(type, true);
                case Messages.Request:
                    var file = await GetOwnFileAsync(session, Messages.Uuid(message, "FileUUID")).ConfigureAwait(false);
                    if (file != null) return new Reply(null, file);
                    return Messages.CreateReply(type, false, "The MVR is not available on this client");
                case Messages.NewSessionHost:
                    return await FollowAsync(session, message, isTrusted).ConfigureAwait(false);
                case { Length: 0 }:
                    return null;
                default:
                    return type.EndsWith(Messages.ReplySuffix, StringComparison.Ordinal) ? (Reply?)null : Messages.CreateReply(type, false, "Unknown message type.");
            }
        }
        catch (Exception e)
        {
            Options.Logger.LogWarning(e, "{Type} of another station could not be processed", type);
            return Messages.CreateReply(type, false, e is MvrXchangeException ? e.Message : "Internal error.");
        }
    }

    private async Task<byte[]?> GetOwnFileAsync(Session session, Guid? file)
    {
        if (file == null && CurrentSceneProvider is { } provider)
        {
            using var limit = new CancellationTokenSource(Options.TransferTimeout);
            var content = (await provider(limit.Token).ConfigureAwait(false)).ToArray();
            var commit = Store(content, MvrDocument.CurrentVersion, "", "", null);
            _ = Task.Run(async () =>
            {
                try
                {
                    await session.CommitAsync(commit, CancellationToken.None).ConfigureAwait(false);
                }
                catch (MvrXchangeException e)
                {
                    Options.Logger.LogWarning(e, "The new commit could not be announced");
                }
            }, CancellationToken.None);
            return content;
        }

        lock (_sync) return file == null ? _own.LastOrDefault().Content : _own.Find(o => o.Commit.FileUuid == file).Content;
    }

    private void AddStation(Session session, MvrStation station, IEnumerable<MvrCommit> commits)
    {
        if (station.Uuid != Station.Uuid)
        {
            bool isNew;
            lock (_sync)
            {
                isNew = !_stations.ContainsKey(station.Uuid);
                _stations[station.Uuid] = (station, session); // a repeated join may bring a new name
            }

            if (isNew) Raise(StationJoined, station);
        }

        AddCommits(session, commits);
    }

    private void AddCommits(Session session, IEnumerable<MvrCommit> commits)
    {
        foreach (var commit in commits)
        {
            if (commit.StationUuid == Station.Uuid || !commit.IsFor(Station.Uuid)) continue;
            lock (_sync)
            {
                var index = _commits.FindIndex(c => c.Commit.FileUuid == commit.FileUuid);
                if (index >= 0)
                {
                    _commits[index] = (commit, session);
                    continue;
                }

                _commits.Add((commit, session));
            }

            Raise(CommitReceived, commit);
        }
    }

    private void RemoveStation(Guid uuid)
    {
        MvrStation station;
        lock (_sync)
        {
            _commits.RemoveAll(c => c.Commit.StationUuid == uuid);
            if (!_stations.Remove(uuid, out var entry)) return;
            station = entry.Station;
        }

        Raise(StationLeft, station);
    }

    private void Raise<T>(EventHandler<T>? handler, T args)
    {
        try
        {
            handler?.Invoke(this, args);
        }
        catch (Exception e)
        {
            Options.Logger.LogError(e, "An event handler failed");
        }
    }

    public async ValueTask DisposeAsync() => await LeaveAsync().ConfigureAwait(false);
}
