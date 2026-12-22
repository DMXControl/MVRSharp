namespace MVRSharp.Xchange;

/// <summary>A participant of an MVR-xchange session.</summary>
/// <param name="Uuid">Persistent identifier of the application on its computer.</param>
/// <param name="Name">Name to show to users.</param>
/// <param name="Provider">Name of the application.</param>
/// <param name="Version">The MVR version it supports. Some applications send 0.0.</param>
public sealed record MvrStation(Guid Uuid, string Name, string Provider, Version Version);

/// <summary>
/// The announcement of an MVR file: one revision of the project. The file itself is fetched with
/// <see cref="MvrXchangeClient.DownloadAsync"/>.
/// </summary>
public sealed record MvrCommit
{
    /// <summary>Identifies the file.</summary>
    public required Guid FileUuid { get; init; }

    /// <summary>The station that has the file.</summary>
    public required Guid StationUuid { get; init; }

    /// <summary>Size in bytes as announced. Not reliable with every application.</summary>
    public long FileSize { get; init; }

    /// <summary>What was changed.</summary>
    public string Comment { get; init; } = "";

    /// <summary>
    /// Suggested file name, empty when there is none. Names received from the network are reduced to a plain file name, so
    /// they can be combined with a folder safely.
    /// </summary>
    public string FileName { get; init; } = "";

    /// <summary>MVR version of the file.</summary>
    public Version Version { get; init; } = new(0, 0);

    /// <summary>The stations the file is meant for; empty for everyone.</summary>
    public IReadOnlyList<Guid> ForStations { get; init; } = [];

    internal bool IsFor(Guid station) => ForStations.Count == 0 || ForStations.Contains(station);
}

/// <summary>The other side refused a request, did not answer or sent something unusable.</summary>
public sealed class MvrXchangeException(string message, Exception? innerException = null) : Exception(message, innerException);
