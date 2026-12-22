using System.Text.Json.Nodes;
using MVRSharp.Xchange.Protocol;

namespace MVRSharp.Xchange.Sessions;

/// <summary>What a session needs from the client.</summary>
internal interface ISessionOwner
{
    MvrXchangeOptions Options { get; }

    JsonObject CreateJoin(bool isReply);

    /// <summary>A station answered our join.</summary>
    void OnJoined(Session session, MvrStation station, IEnumerable<MvrCommit> commits);

    void OnLeft(Session session, Guid station);

    /// <summary>Processes a request of another station and returns the reply.</summary>
    /// <param name="isTrusted">True when the sender is known to be part of the session.</param>
    Task<Reply?> HandleAsync(Session session, JsonObject message, bool isTrusted);
}

/// <summary>The connection to the other stations, in one of the two modes.</summary>
internal abstract class Session(ISessionOwner owner) : IAsyncDisposable
{
    protected ISessionOwner Owner { get; } = owner;
    protected MvrXchangeOptions Options => Owner.Options;

    public abstract bool IsConnected { get; }

    /// <summary>Starts the session and joins the stations that are there.</summary>
    public abstract Task StartAsync(CancellationToken cancellation);

    public abstract Task CommitAsync(MvrCommit commit, CancellationToken cancellation);

    /// <summary>Fetches a file; the last one when <paramref name="file"/> is <c>null</c>.</summary>
    public abstract Task<byte[]> RequestAsync(Guid? file, Guid? station, long expectedSize, CancellationToken cancellation);

    /// <summary>Tells the others to move to another group or server.</summary>
    public abstract Task AnnounceNewHostAsync(JsonObject message, CancellationToken cancellation);

    /// <summary>Another station joined us.</summary>
    public virtual void OnStationJoined(Guid station)
    {
    }

    public virtual void OnStationLeft(Guid station)
    {
    }

    /// <summary>Says goodbye to the other stations.</summary>
    public abstract Task LeaveAsync();

    public abstract ValueTask DisposeAsync();

    protected static byte[] GetFile(Reply reply)
    {
        if (reply.File is { Length: > 0 } file) return file;
        var reason = reply.Message == null ? "" : Messages.Text(reply.Message, "Message");
        throw new MvrXchangeException(reason.Length > 0 ? reason : "The station does not have the file.");
    }

    protected (MvrStation Station, List<MvrCommit> Commits) ReadJoinReply(Reply reply)
    {
        if (reply.Message is not { } message || Messages.Type(message) != Messages.Join + Messages.ReplySuffix)
            throw new MvrXchangeException("The station sent an unexpected answer.");
        if (!Messages.IsOk(message)) throw new MvrXchangeException($"The station refused to be joined: {Messages.Text(message, "Message")}");
        var station = Messages.ReadStation(message);
        return (station, Messages.ReadCommits(message, station.Uuid));
    }
}
