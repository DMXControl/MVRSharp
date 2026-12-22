using System.Net;

namespace MVRSharp.Xchange.Discovery;

/// <summary>A station found in the local network.</summary>
/// <param name="InstanceName">The name in front of the service type: the group, optionally preceded by something unique and a dot.</param>
/// <param name="StationUuid">From the TXT record; <c>null</c> when the station does not say.</param>
internal sealed record DiscoveredStation(string InstanceName, string StationName, Guid? StationUuid, IPEndPoint EndPoint)
{
    /// <summary>Name of the MVR-xchange group.</summary>
    public string Group => InstanceName[(InstanceName.LastIndexOf('.') + 1)..];
}

/// <summary>Announces the own station and finds others. Replaced by a fake in the tests.</summary>
internal interface IServiceDiscovery : IDisposable
{
    /// <summary>A station was found, also when it is seen again.</summary>
    event Action<DiscoveredStation>? Found;

    /// <summary>A station said goodbye or was not seen for too long.</summary>
    event Action<DiscoveredStation>? Lost;

    void Advertise(DiscoveredStation station);

    /// <summary>Asks the network for stations.</summary>
    void Browse();
}
