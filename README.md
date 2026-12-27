# MVRSharp

[![Build](https://github.com/DMXControl/MVRSharp/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/DMXControl/MVRSharp/actions/workflows/ci.yml?query=branch%3Amain)
[![Tests](https://raw.githubusercontent.com/DMXControl/MVRSharp/badges/tests.svg)](https://github.com/DMXControl/MVRSharp/actions/workflows/ci.yml?query=branch%3Amain)
[![Coverage](https://raw.githubusercontent.com/DMXControl/MVRSharp/badges/coverage.svg)](https://github.com/DMXControl/MVRSharp/blob/badges/coverage.md)

Read, write, create, validate and share [MVR](https://gdtf.eu/mvr/prologue/introduction/) scenes in .NET.

MVR (My Virtual Rig, DIN SPEC 15801) exchanges whole scenes between planning tools, lighting consoles and
visualizers: fixtures with patch and position, trusses, scene objects, layers, classes and the GDTF fixture types they
use. MVRSharp builds on [GDTFSharp](https://github.com/DMXControl/GDTFSharp) for the fixture types.

| Package | Target | Content |
|---|---|---|
| `MVRSharp` | `netstandard2.1` | Import, export, scene model, validation |
| `MVRSharp.Xchange` | `net8.0` | Sharing MVR files over the network (MVR-xchange) |

- Targets **MVR 1.6**. Older files are read; files are written as 1.6.
- Lenient reader with diagnostics (location, line) and an optional strict mode.
- Unknown or vendor-specific content is kept and written back.

## Importing

```csharp
using MVRSharp;

var result = MvrArchive.Load("show.mvr");
foreach (var diagnostic in result.Diagnostics)
    Console.WriteLine(diagnostic);

var archive = result.Archive;
foreach (var fixture in archive.Document.Scene.AllFixtures())
{
    var mode = archive.GetDmxMode(fixture);          // a GDTFSharp DmxMode from the embedded GDTF
    var patch = archive.GetDmxRanges(fixture);       // the channels in use, empty when not patched
    Console.WriteLine($"{fixture.FixtureId} {fixture.Name}: {mode?.Name} at {string.Join(", ", patch)}");
}
```

Problems are collected as diagnostics and a sensible value is used. Pass `new MvrReadOptions { Strict = true }` to throw
an `MvrReadException` on the first error instead.

## Creating and exporting

```csharp
using GDTFSharp;
using MVRSharp;
using MVRSharp.Models;
using MVRSharp.Types;
using DmxAddress = GDTFSharp.Types.DmxAddress;

var archive = new MvrArchive(new MvrDocument("My application", "1.0"));
var layer = new Layer("Light");
archive.Document.Scene.Layers.Add(layer);

layer.Children.Add(new Fixture("Par 1")
{
    GdtfSpec = archive.AddGdtf(GdtfArchive.Load("Generic@Par.gdtf").Archive),
    GdtfMode = "4 channel",
    FixtureId = "101",
    Addresses = { new Address(DmxAddress.FromUniverse(2, 10)) },
    Matrix = MvrMatrix.CreateTranslation(1000, 2000, 5000)     // millimetres, Z is up
});

foreach (var diagnostic in archive.Validate().Diagnostics)
    Console.WriteLine(diagnostic);
archive.Save("show.mvr");
```

- `Provider` and `ProviderVersion` name the application that **wrote** the file. Set them when you save a file that was
  imported from somewhere else.
- `archive.Resources` holds all other files of the archive: GDTFs, 3D models, textures.
- References (`Class`, `Position`, `Focus`, `Multipatch`, …) are object references. When the target is missing, the UUID
  is kept.
- `MvrMatrix` follows the convention of `System.Numerics` and is relative to the parent object.

## Sharing over the network

`MVRSharp.Xchange` implements both modes of MVR-xchange. Stations announce files; whoever wants one fetches it.

```csharp
using MVRSharp.Xchange;

await using var client = new MvrXchangeClient(new MvrXchangeOptions
{
    Provider = "My application",
    StationName = "My application on FOH",
    StationUuid = settings.StationUuid            // generate once and store it
});
client.StationJoined += (_, station) => Console.WriteLine($"{station.Name} is here");
client.CommitReceived += async (_, commit) =>
{
    var result = await client.DownloadAsync(commit);
    Console.WriteLine($"{commit.Comment}: {result.Archive.Document.Scene.AllFixtures().Count()} fixtures");
};

await client.JoinGroupAsync("Default");                       // local network, found by mDNS
// await client.ConnectAsync(new Uri("ws://server:4999"));    // or a server, also across networks

await client.CommitAsync(archive, "Moved the front truss", "show.mvr");
```

- Events are raised on background threads.
- `DownloadLatestAsync(station)` fetches the current state of a station. Set `CurrentSceneProvider` to create yours on demand.
- `MoveToGroupAsync` and `MoveToServerAsync` move the whole session. `AcceptSessionMove` lets the user decide whether to follow others.
- `new MvrXchangeServer(options, port).Start()` hosts a WebSocket session. The server passes files on and stores none.

**Security:** MVR-xchange has neither authentication nor encryption. Everyone who reaches the group or the server can read
the shared files and offer own ones. Do not expose a server to the internet without a reverse proxy that adds both.

## Development

```sh
./scripts/fetch-testdata.sh   # official MVR schema, optional
dotnet test
```

Put `.mvr` files into `MVRSharp.Tests/TestData/External/scenes` (git-ignored) to include them in the round trip test.
One test needs multicast in the local network; it is skipped when the environment variable `CI` is set.

## License

[MIT](LICENSE)
