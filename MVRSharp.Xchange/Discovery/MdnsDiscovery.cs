using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;

namespace MVRSharp.Xchange.Discovery;

/// <summary>
/// Finds and announces <c>_mvrxchange._tcp</c> services by multicast DNS (RFC 6762, RFC 6763) on IPv4. Shares port 5353
/// with the mDNS service of the operating system.
/// </summary>
internal sealed class MdnsDiscovery : IServiceDiscovery
{
    public const string ServiceType = "_mvrxchange._tcp.local";
    private const string ServiceList = "_services._dns-sd._udp.local";
    private const int Port = 5353;
    private const uint Ttl = 120;
    private static readonly IPAddress Group = IPAddress.Parse("224.0.0.251");

    private readonly ILogger _logger;
    private readonly Socket _socket;
    private readonly List<IPAddress> _interfaces = [];
    private readonly Dictionary<(string Name, IPEndPoint EndPoint), (DiscoveredStation Station, DateTime Expires)> _found = [];
    private readonly CancellationTokenSource _stop = new();
    private readonly string _hostName = $"{Environment.MachineName.Replace('.', '-')}.local";
    private readonly object _sync = new();
    private DiscoveredStation? _own;

    public event Action<DiscoveredStation>? Found;
    public event Action<DiscoveredStation>? Lost;

    public MdnsDiscovery(ILogger logger)
    {
        _logger = logger;
        _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            _socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.PacketInformation, true);
            _socket.Bind(new IPEndPoint(IPAddress.Any, Port));
            _socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
        }
        catch
        {
            _socket.Dispose();
            throw;
        }

        foreach (var address in LocalAddresses())
        {
            try
            {
                _socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, new MulticastOption(Group, address));
                _interfaces.Add(address);
            }
            catch (SocketException e)
            {
                _logger.LogDebug(e, "mDNS cannot join the multicast group on {Address}", address);
            }
        }

        _ = Task.Run(ReceiveAsync);
        _ = Task.Run(ExpireAsync);
    }

    private static IEnumerable<IPAddress> LocalAddresses() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback && n.SupportsMulticast)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(a => a.Address)
            .Where(a => a.AddressFamily == AddressFamily.InterNetwork);

    // ---- Own station ----------------------------------------------------------------------------------------------

    public void Advertise(DiscoveredStation station)
    {
        lock (_sync) _own = station;
        _ = Task.Run(async () =>
        {
            for (var i = 0; i < 2; i++) // twice, one second apart (RFC 6762, 8.3)
            {
                foreach (var address in _interfaces) Send(Describe(station, address, Ttl), address);
                await Task.Delay(1000, _stop.Token).ConfigureAwait(false);
            }
        });
    }

    private DnsMessage Describe(DiscoveredStation station, IPAddress address, uint ttl)
    {
        var fullName = $"{station.InstanceName}.{ServiceType}";
        var message = new DnsMessage { IsResponse = true, IsAuthoritative = true };
        message.Answers.Add(new DnsRecord(ServiceType, DnsType.PTR, ttl, fullName));
        message.Additionals.Add(new DnsRecord(fullName, DnsType.SRV, ttl, new DnsSrv(0, 0, (ushort)station.EndPoint.Port, _hostName), true));
        message.Additionals.Add(new DnsRecord(fullName, DnsType.TXT, ttl, new List<string>
        {
            "StationName=" + station.StationName,
            "StationUUID=" + station.StationUuid?.ToString("D").ToUpperInvariant()
        }, true));
        // The host lives on when the station goes, so its address never gets a goodbye.
        if (ttl > 0) message.Additionals.Add(new DnsRecord(_hostName, DnsType.A, ttl, address));
        return message;
    }

    public void Browse()
    {
        var query = new DnsMessage();
        query.Questions.Add(new DnsQuestion(ServiceType, DnsType.PTR));
        foreach (var address in _interfaces) Send(query, address);
    }

    private void Send(DnsMessage message, IPAddress via, IPEndPoint? to = null)
    {
        try
        {
            var bytes = message.ToBytes();
            lock (_socket)
            {
                _socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, via.GetAddressBytes());
                _socket.SendTo(bytes, to ?? new IPEndPoint(Group, Port));
            }
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            _logger.LogDebug(e, "mDNS cannot send on {Address}", via);
        }
    }

    // ---- Receiving ------------------------------------------------------------------------------------------------

    private async Task ReceiveAsync()
    {
        var buffer = new byte[9000];
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var result = await _socket.ReceiveMessageFromAsync(buffer, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), _stop.Token).ConfigureAwait(false);
                var from = (IPEndPoint)result.RemoteEndPoint;
                var message = DnsMessage.Parse(buffer.AsSpan(0, result.ReceivedBytes));
                if (message.IsResponse) OnResponse(message, from.Address);
                else OnQuery(message, from);
            }
            catch (Exception) when (_stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                // Anything can arrive on this port; a broken packet must not stop the discovery.
                _logger.LogTrace(e, "An mDNS message could not be processed");
            }
        }
    }

    private void OnQuery(DnsMessage query, IPEndPoint from)
    {
        DiscoveredStation? own;
        lock (_sync) own = _own;
        if (own == null) return;

        var local = InterfaceFor(from.Address);
        if (local == null) return;
        foreach (var question in query.Questions)
        {
            if (question.Type is DnsType.PTR && Same(question.Name, ServiceList))
            {
                var services = new DnsMessage { IsResponse = true, IsAuthoritative = true };
                services.Answers.Add(new DnsRecord(ServiceList, DnsType.PTR, Ttl, ServiceType));
                Send(services, local);
                continue;
            }

            if (!Same(question.Name, ServiceType) && !Same(question.Name, $"{own.InstanceName}.{ServiceType}") && !Same(question.Name, _hostName)) continue;
            var response = Describe(own, local, Ttl);
            if (from.Port != Port) // a simple resolver that does not listen to multicast (RFC 6762, 6.7)
            {
                var unicast = new DnsMessage { Id = query.Id, IsResponse = true, IsAuthoritative = true };
                unicast.Questions.AddRange(query.Questions);
                unicast.Answers.AddRange(response.Answers.Select(r => r with { Ttl = 10, CacheFlush = false }));
                unicast.Additionals.AddRange(response.Additionals.Select(r => r with { Ttl = 10, CacheFlush = false }));
                Send(unicast, local, from);
            }
            else
            {
                Send(response, local);
            }

            return; // the response contains everything
        }
    }

    /// <summary>The local address in the subnet of the sender.</summary>
    private IPAddress? InterfaceFor(IPAddress sender)
    {
        if (_interfaces.Contains(sender)) return sender;
        var addresses = NetworkInterface.GetAllNetworkInterfaces().SelectMany(n => n.GetIPProperties().UnicastAddresses);
        foreach (var info in addresses.Where(a => _interfaces.Contains(a.Address)))
        {
            var (mask, a, b) = (info.IPv4Mask.GetAddressBytes(), info.Address.GetAddressBytes(), sender.GetAddressBytes());
            if (mask.Select((m, i) => (a[i] & m) == (b[i] & m)).All(same => same)) return info.Address;
        }

        return _interfaces.FirstOrDefault();
    }

    private void OnResponse(DnsMessage response, IPAddress sender)
    {
        var records = response.AllRecords.ToList();
        foreach (var fullName in records.Where(r => r.Type == DnsType.PTR && r.Ttl == 0 && Same(r.Name, ServiceType)).Select(r => r.Data).OfType<string>())
        {
            var port = (Find(records, fullName, DnsType.SRV)?.Data as DnsSrv)?.Port;
            Remove(k => Same(k.Name, fullName) && k.EndPoint.Address.Equals(sender) && (port == null || port == k.EndPoint.Port));
        }

        foreach (var record in records.Where(r => r is { Type: DnsType.SRV, Ttl: > 0 } && r.Name.EndsWith("." + ServiceType, StringComparison.OrdinalIgnoreCase)))
        {
            if (record.Data is not DnsSrv { Port: > 0 } srv) continue;
            var txt = Find(records, record.Name, DnsType.TXT)?.Data as List<string> ?? [];
            var addresses = records.Where(r => r.Type == DnsType.A && Same(r.Name, srv.Target)).Select(r => r.Data).OfType<IPAddress>().ToList();
            var address = addresses.Count == 0 || addresses.Contains(sender) ? sender : addresses[0];
            var instanceName = record.Name[..^(ServiceType.Length + 1)];
            var station = new DiscoveredStation(instanceName, Txt("StationName") ?? "", Guid.TryParse(Txt("StationUUID"), out var uuid) ? uuid : null,
                new IPEndPoint(address, srv.Port));
            lock (_sync)
            {
                if (_own != null && _own.StationUuid == station.StationUuid && _own.EndPoint.Port == srv.Port) continue;
                _found[(record.Name.ToLowerInvariant(), station.EndPoint)] = (station, DateTime.UtcNow.AddSeconds(Math.Clamp(record.Ttl, 30, 4500)));
            }

            Found?.Invoke(station);

            string? Txt(string key) => txt.FirstOrDefault(t => t.StartsWith(key + "=", StringComparison.OrdinalIgnoreCase))?[(key.Length + 1)..];
        }
    }

    private static DnsRecord? Find(List<DnsRecord> records, string name, DnsType type) => records.FirstOrDefault(r => r.Type == type && Same(r.Name, name));

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private async Task ExpireAsync()
    {
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(5), _stop.Token).ConfigureAwait(false);
                var now = DateTime.UtcNow;
                Remove(k => _found[k].Expires < now);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void Remove(Func<(string Name, IPEndPoint EndPoint), bool> predicate)
    {
        List<DiscoveredStation> lost;
        lock (_sync)
        {
            var keys = _found.Keys.Where(predicate).ToList();
            lost = keys.Select(k => _found[k].Station).ToList();
            foreach (var key in keys) _found.Remove(key);
        }

        foreach (var station in lost) Lost?.Invoke(station);
    }

    public void Dispose()
    {
        DiscoveredStation? own;
        lock (_sync) (own, _own) = (_own, null);
        if (_stop.IsCancellationRequested) return;
        if (own != null)
            foreach (var address in _interfaces) Send(Describe(own, address, ttl: 0), address);
        _stop.Cancel();
        _socket.Dispose();
    }
}
