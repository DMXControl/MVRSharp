using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using MVRSharp.Xchange;
using MVRSharp.Xchange.Discovery;
using MVRSharp.Xchange.Protocol;

namespace MVRSharp.Tests;

public class XchangeTests
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>Stands in for the multicast network: everyone sees everyone.</summary>
    private sealed class FakeNetwork
    {
        private readonly List<Endpoint> _all = [];

        public IServiceDiscovery Create()
        {
            var endpoint = new Endpoint(this);
            lock (_all) _all.Add(endpoint);
            return endpoint;
        }

        private sealed class Endpoint(FakeNetwork network) : IServiceDiscovery
        {
            private DiscoveredStation? _own;
            public event Action<DiscoveredStation>? Found;
            public event Action<DiscoveredStation>? Lost;

            private List<Endpoint> Others()
            {
                lock (network._all) return network._all.Where(e => e != this).ToList();
            }

            public void Advertise(DiscoveredStation station)
            {
                _own = station;
                foreach (var other in Others()) other.Found?.Invoke(station);
            }

            public void Browse()
            {
                foreach (var other in Others())
                    if (other._own is { } station) Found?.Invoke(station);
            }

            public void Dispose()
            {
                lock (network._all) network._all.Remove(this);
                if (_own != null)
                    foreach (var other in Others()) other.Lost?.Invoke(_own);
            }
        }
    }

    private static MvrXchangeOptions Options(string name, FakeNetwork? network = null) => new()
    {
        Provider = "Test",
        StationName = name,
        StationUuid = Guid.NewGuid(),
        Timeout = TimeSpan.FromSeconds(5),
        ListenAddress = IPAddress.Loopback,
        DiscoveryFactory = network == null ? null : network.Create
    };

    private static async Task Eventually(Func<bool> condition, string what, int seconds = 10)
    {
        for (var end = DateTime.UtcNow.AddSeconds(seconds); !condition(); await Task.Delay(20, Cancel))
            Assert.True(DateTime.UtcNow < end, "Did not happen: " + what);
    }

    // ---- TCP mode -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task GroupSharesFiles()
    {
        var network = new FakeNetwork();
        await using var a = new MvrXchangeClient(Options("A", network));
        await using var b = new MvrXchangeClient(Options("B", network));
        await using var other = new MvrXchangeClient(Options("Other", network));
        var before = await a.CommitAsync(TestScene.CreateSimple(), "before", "scene.mvr", cancellation: Cancel);

        await a.JoinGroupAsync("Show", Cancel);
        await b.JoinGroupAsync("show", Cancel);
        await other.JoinGroupAsync("Elsewhere", Cancel);
        await Eventually(() => a.Stations.Count == 1 && b.Commits.Count == 1, "join");
        Assert.Equal("A", b.Stations[0].Name);
        Assert.Equal(before.FileUuid, b.Commits[0].FileUuid);

        MvrCommit? received = null;
        b.CommitReceived += (_, c) => received = c;
        await a.CommitAsync(TestScene.CreateFull(), "Größe geändert", cancellation: Cancel);
        await Eventually(() => received != null, "commit");
        Assert.Equal("Größe geändert", received!.Comment);
        var result = await b.DownloadAsync(received, Cancel);
        Assert.Empty(result.Diagnostics);
        Assert.Equal(TestScene.CreateFull().Document.Scene.AllObjects().Count(), result.Archive.Document.Scene.AllObjects().Count());
        Assert.Empty(other.Stations);

        await a.LeaveAsync();
        await Eventually(() => b.Stations.Count == 0 && b.Commits.Count == 0, "leave");
        await Assert.ThrowsAsync<MvrXchangeException>(() => b.DownloadAsync(received, Cancel));
    }

    [Fact]
    public async Task CommitForSomeStationsOnly()
    {
        var network = new FakeNetwork();
        await using var a = new MvrXchangeClient(Options("A", network));
        await using var b = new MvrXchangeClient(Options("B", network));
        await using var c = new MvrXchangeClient(Options("C", network));
        foreach (var client in new[] { a, b, c }) await client.JoinGroupAsync("Show", Cancel);
        await Eventually(() => a.Stations.Count == 2, "join");
        await a.CommitAsync(TestScene.CreateSimple(), forStations: [b.Station.Uuid], cancellation: Cancel);
        await Eventually(() => b.Commits.Count == 1, "commit");
        Assert.Empty(c.Commits);
    }

    [Fact]
    public async Task LatestFileIsCreatedOnDemand()
    {
        var network = new FakeNetwork();
        await using var a = new MvrXchangeClient(Options("A", network)) { CurrentSceneProvider = _ => Task.FromResult(TestScene.CreateSimple()) };
        await using var b = new MvrXchangeClient(Options("B", network));
        await a.JoinGroupAsync("Show", Cancel);
        await b.JoinGroupAsync("Show", Cancel);
        await Eventually(() => a.Stations.Count == 1 && b.Stations.Count == 1, "join");
        Assert.Single((await b.DownloadLatestAsync(b.Stations[0], Cancel)).Archive.Document.Scene.AllFixtures());
        await Eventually(() => b.Commits.Count == 1, "announcement of the new file");
        await Assert.ThrowsAsync<MvrXchangeException>(() => a.DownloadLatestAsync(a.Stations[0], Cancel));
    }

    /// <summary>The exact bytes of a conversation: one connection per message, big-endian header.</summary>
    [Fact]
    public async Task WireFormatOfTheTcpMode()
    {
        var network = new FakeNetwork();
        var discovery = network.Create();
        DiscoveredStation? found = null;
        discovery.Found += s => found = s;
        await using var a = new MvrXchangeClient(Options("A", network));
        var commit = await a.CommitAsync([1, 2, 3], new Version(1, 6), cancellation: Cancel);
        await a.JoinGroupAsync("Show", Cancel);
        await Eventually(() => found != null, "announcement");
        Assert.Equal("Show", found!.Group);

        async Task<(byte[] Header, byte[] Payload)> Send(string json)
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, found.EndPoint.Port, Cancel);
            var payload = Encoding.UTF8.GetBytes(json);
            byte[] request = [0, 0x0B, 0xE1, 0xBA, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, (byte)payload.Length, .. payload];
            // In pieces, as it may arrive over a network.
            await client.GetStream().WriteAsync(request.AsMemory(0, 10), Cancel);
            await Task.Delay(20, Cancel);
            await client.GetStream().WriteAsync(request.AsMemory(10), Cancel);
            var header = new byte[28];
            await client.GetStream().ReadExactlyAsync(header, Cancel);
            var answer = new byte[BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(20))];
            await client.GetStream().ReadExactlyAsync(answer, Cancel);
            return (header, answer);
        }

        var (_, join) = await Send("""{"Type":"MVR_JOIN","Provider":"X","StationName":"Client 1","verMajor":0,"verMinor":0,"StationUUID":"0100007F-0200-0004-845C-AABA000269BC","Commits":[]}""");
        var text = Encoding.UTF8.GetString(join);
        Assert.Contains("\"Type\":\"MVR_JOIN_RET\",\"OK\":true", text);
        Assert.Contains(commit.FileUuid.ToString().ToUpperInvariant(), text);
        Assert.Equal("Client 1", a.Stations.Single().Name);

        await Send("""{"Type":"MVR_COMMIT","verMajor":0,"verMinor":0,"FileSize":2000,"FileUUID":"843F8933-C55B-0005-85D0-000000000000","StationUUID":"0100007F-0200-0004-845C-AABA000269BC","ForStationsUUID":[],"Comment":"Hello","FileName":"..\\..\\evil.mvr"}""");
        Assert.Equal("evil.mvr", a.Commits.Single().FileName);

        var (header, file) = await Send($$"""{"Type":"MVR_REQUEST","FileUUID":"{{commit.FileUuid}}","FromStationUUID":[]}""");
        Assert.Equal(1, header[19]); // package type: file
        Assert.Equal(new byte[] { 1, 2, 3 }, file);

        (header, file) = await Send("""{"Type":"MVR_REQUEST","FileUUID":"843F8933-C55B-0005-85D0-000000000000","FromStationUUID":"",}""");
        Assert.Equal(0, header[19]);
        Assert.Contains("\"Type\":\"MVR_REQUEST_RET\",\"OK\":false", Encoding.UTF8.GetString(file));

        // Nobody has joined from this address by discovery, so nobody can move the session.
        (_, var moved) = await Send("""{"Type":"MVR_NEW_SESSION_HOST","ServiceName":"","ServiceURL":"ws://127.0.0.1:1"}""");
        Assert.Contains("\"OK\":false", Encoding.UTF8.GetString(moved));

        await Send("""{"Type":"MVR_LEAVE","StationUUID":"0100007F-0200-0004-845C-AABA000269BC"}""");
        Assert.Empty(a.Stations);
    }

    [Fact]
    public async Task PackagesAreJoinedAndLimited()
    {
        static byte[] Create(uint number, uint count, uint type, ulong length, byte[] payload)
        {
            var bytes = new byte[28 + payload.Length];
            uint[] fields = [778682, 1, number, count, type];
            for (var i = 0; i < 5; i++) BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(i * 4), fields[i]);
            BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(20), length);
            payload.CopyTo(bytes, 28);
            return bytes;
        }

        var stream = new MemoryStream([.. Create(0, 2, 1, 2, [1, 2]), .. Create(1, 2, 1, 1, [3])]);
        Assert.Equal(new byte[] { 1, 2, 3 }, (await Package.ReadAsync(stream, 3, Cancel))!.Value.File);
        Assert.Null(await Package.ReadAsync(stream, 3, Cancel));

        foreach (var bad in new[]
                 {
                     Create(0, 1, 1, ulong.MaxValue, [1]), Create(0, 1, 1, 4, [1, 2, 3, 4]), Create(1, 2, 1, 1, [1]), Create(0, 1, 7, 1, [1]),
                     Create(0, 1, 1, 3, [1]), Create(0, 1, 0, 1, [1]), new byte[28], new byte[5]
                 })
            await Assert.ThrowsAsync<MvrXchangeException>(() => Package.ReadAsync(new MemoryStream(bad), 3, Cancel));
    }

    [Theory]
    [InlineData("a/b\\c.mvr", "c.mvr")]
    [InlineData("C:evil.mvr", "C_evil.mvr")]
    [InlineData("..", "")]
    [InlineData("Größe 1.mvr", "Größe 1.mvr")]
    public void ReceivedFileNamesAreSafe(string name, string expected) => Assert.Equal(expected, Messages.SafeFileName(name));

    [Fact]
    public async Task FindsStationsByMulticast()
    {
        Assert.SkipWhen(Environment.GetEnvironmentVariable("CI") != null, "Needs a network with multicast");
        MvrXchangeOptions Real(string name) => new() { Provider = "Test", StationName = name, StationUuid = Guid.NewGuid() };
        var group = "Test" + Guid.NewGuid().ToString("N")[..8];
        await using var a = new MvrXchangeClient(Real("A"));
        await using var b = new MvrXchangeClient(Real("B"));
        await a.JoinGroupAsync(group, Cancel);
        await b.JoinGroupAsync(group, Cancel);
        await Eventually(() => a.Stations.Count == 1 && b.Stations.Count == 1, "discovery", 15);
        await a.CommitAsync(TestScene.CreateSimple(), "over the network", cancellation: Cancel);
        await Eventually(() => b.Commits.Count == 1, "commit");
        Assert.Empty((await b.DownloadAsync(b.Commits[0], Cancel)).Diagnostics);
        await a.LeaveAsync();
        await Eventually(() => b.Stations.Count == 0, "leave");
    }

    // ---- WebSocket mode -------------------------------------------------------------------------------------------

    private static (MvrXchangeServer Server, Uri Url) StartServer(int port = 0)
    {
        var server = new MvrXchangeServer(Options("Server"), port);
        server.Start();
        return (server, new Uri($"ws://127.0.0.1:{server.Port}/"));
    }

    [Fact]
    public async Task ServerPassesCommitsAndFiles()
    {
        var (server, url) = StartServer();
        await using var _ = server;
        await using var a = new MvrXchangeClient(Options("A"));
        await using var b = new MvrXchangeClient(Options("B"));
        await a.CommitAsync(TestScene.CreateSimple(), "first", cancellation: Cancel);
        await a.ConnectAsync(url, Cancel);
        await b.ConnectAsync(url, Cancel);
        Assert.Equal("Server", b.Stations.Single().Name);
        Assert.Equal("first", b.Commits.Single().Comment);

        // Larger than one frame, in both directions at the same time.
        var big = new byte[3_000_000];
        new Random(1).NextBytes(big);
        var fromA = await a.CommitAsync(big, new Version(1, 6), "big", cancellation: Cancel);
        var fromB = await b.CommitAsync(big, new Version(1, 6), "big", cancellation: Cancel);
        await Eventually(() => a.Commits.Count == 1 && b.Commits.Count == 2, "commits");
        var files = await Task.WhenAll(a.DownloadFileAsync(a.Commits[0], Cancel), b.DownloadFileAsync(b.Commits[1], Cancel), b.DownloadFileAsync(b.Commits[1], Cancel));
        Assert.All(files, f => Assert.True(big.AsSpan().SequenceEqual(f)));
        Assert.Equal((fromB.FileUuid, fromA.FileUuid), (a.Commits[0].FileUuid, b.Commits[1].FileUuid));
        Assert.Empty((await b.DownloadAsync(b.Commits[0], Cancel)).Diagnostics);

        var gone = b.Commits[0];
        await a.LeaveAsync();
        await Eventually(() => server.Stations.Count == 1, "leave");
        await Assert.ThrowsAsync<MvrXchangeException>(() => b.DownloadFileAsync(gone, Cancel));
        Assert.True(b.IsConnected);
    }

    [Fact]
    public async Task FileInSeveralMessages()
    {
        var (server, url) = StartServer();
        await using var _ = server;
        var file = TestScene.CreateSimple().ToArray();
        var station = Guid.NewGuid();
        using var socket = new ClientWebSocket();
        await socket.ConnectAsync(url, Cancel);
        async Task Text(string json) => await socket.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, Cancel);
        async Task<string> Receive()
        {
            var buffer = new byte[65536];
            var result = await socket.ReceiveAsync(buffer, Cancel);
            return Encoding.UTF8.GetString(buffer, 0, result.Count);
        }

        // The announced size is wrong, which happens; the end of the zip archive counts.
        await Text($$"""{"Type":"MVR_JOIN","Provider":"X","StationName":"Pieces","StationUUID":"{{station}}","Commits":[{"FileUUID":"{{Guid.NewGuid()}}","FileSize":9999999}]}""");
        Assert.Contains("MVR_JOIN_RET", await Receive());

        await using var b = new MvrXchangeClient(Options("B"));
        await b.ConnectAsync(url, Cancel);
        var download = b.DownloadFileAsync(b.Commits.Single(), Cancel);
        Assert.Contains("MVR_REQUEST", await Receive());
        foreach (var piece in file.Chunk(500)) await socket.SendAsync(piece, WebSocketMessageType.Binary, true, Cancel);
        Assert.Equal(file, await download);
    }

    [Fact]
    public async Task ReconnectsToARestartedServer()
    {
        var (server, url) = StartServer();
        await using var a = new MvrXchangeClient(Options("A"));
        await a.CommitAsync(TestScene.CreateSimple(), cancellation: Cancel);
        await a.ConnectAsync(url, Cancel);
        await server.DisposeAsync();
        await Eventually(() => !a.IsConnected && a.Stations.Count == 0, "loss of the connection");
        var (restarted, _) = StartServer(url.Port);
        await using var running = restarted;
        await Eventually(() => a.IsConnected && restarted.Commits.Count == 1, "reconnect", 15);
    }

    [Fact]
    public async Task UnreachableServer()
    {
        var (server, url) = StartServer();
        await server.DisposeAsync();
        await using var a = new MvrXchangeClient(Options("A"));
        await Assert.ThrowsAsync<MvrXchangeException>(() => a.ConnectAsync(url, Cancel));
        Assert.False(a.IsConnected);
        await Assert.ThrowsAsync<ArgumentException>(() => a.ConnectAsync(new Uri("http://localhost"), Cancel));
        await Assert.ThrowsAsync<ArgumentException>(() => a.JoinGroupAsync("a.b", Cancel));
    }

    // ---- Moving ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task SessionMovesBetweenGroupAndServer()
    {
        var network = new FakeNetwork();
        var (server, url) = StartServer();
        await using var _ = server;
        await using var a = new MvrXchangeClient(Options("A", network));
        await using var b = new MvrXchangeClient(Options("B", network));
        await using var stubborn = new MvrXchangeClient(Options("C", network)) { AcceptSessionMove = (_, _) => false };
        await a.CommitAsync(TestScene.CreateSimple(), cancellation: Cancel);
        foreach (var client in new[] { a, b, stubborn }) await client.JoinGroupAsync("Show", Cancel);
        await Eventually(() => a.Stations.Count == 2 && b.Stations.Count == 2 && b.Commits.Count == 1, "join");

        await a.MoveToServerAsync(url, Cancel);
        Assert.Equal(url, a.ServerUrl);
        await Eventually(() => b.ServerUrl == url, "move to the server");
        Assert.Equal("Show", stubborn.Group);
        Assert.Equal("Server", b.Stations.Single().Name);
        Assert.Empty((await b.DownloadAsync(b.Commits.Single(), Cancel)).Diagnostics);

        await a.MoveToGroupAsync("Next", Cancel);
        await Eventually(() => b.Group == "Next", "move to the group");
        await Eventually(() => a.Stations.Any(s => s.Name == "B") && b.Stations.Any(s => s.Name == "A") && b.Commits.Count == 1, "join in the group");
        Assert.Empty((await b.DownloadAsync(b.Commits.Single(), Cancel)).Diagnostics);
    }
}
