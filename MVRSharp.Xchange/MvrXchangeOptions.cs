using System.Net;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MVRSharp.Xchange.Discovery;

namespace MVRSharp.Xchange;

/// <summary>Describes the own station and limits for the traffic with others.</summary>
public sealed class MvrXchangeOptions
{
    /// <summary>Name of the application.</summary>
    public required string Provider { get; init; }

    /// <summary>Name other users see, e.g. the application and the computer.</summary>
    public required string StationName { get; init; }

    /// <summary>
    /// Identifies the station. Generate it once and store it: it has to stay the same when the application is started
    /// again on the same computer.
    /// </summary>
    public required Guid StationUuid { get; init; }

    /// <summary>How long to wait for connections and answers.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>How long a file transfer may take.</summary>
    public TimeSpan TransferTimeout { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Larger files are refused. 1 GiB by default.</summary>
    public long MaxFileSize { get; init; } = 1L << 30;

    /// <summary>How many of the own files stay available; the oldest are dropped first.</summary>
    public int MaxOwnCommits { get; init; } = 10;

    public ILogger Logger { get; init; } = NullLogger.Instance;

    // For the tests: everything on loopback, without multicast.
    internal Func<IServiceDiscovery>? DiscoveryFactory { get; init; }
    internal IPAddress ListenAddress { get; init; } = IPAddress.Any;
    internal IServiceDiscovery CreateDiscovery() => DiscoveryFactory?.Invoke() ?? new MdnsDiscovery(Logger);
}
