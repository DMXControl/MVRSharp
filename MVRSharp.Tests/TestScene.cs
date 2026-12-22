using System.Net;
using System.Numerics;
using System.Xml.Linq;
using GDTFSharp;
using GDTFSharp.Models;
using GDTFSharp.Types;
using MVRSharp.Models;
using MVRSharp.Types;

namespace MVRSharp.Tests;

/// <summary>Scenes built in code.</summary>
internal static class TestScene
{
    public const string GdtfName = "Generic@Par.gdtf";

    /// <summary>A fixture type with the mode "4 channel".</summary>
    public static GdtfArchive CreateGdtf()
    {
        var type = new FixtureType(new Name("Par"), Guid.NewGuid()) { Manufacturer = "Generic" };
        var group = new FeatureGroup(new Name("Dimmer"));
        var feature = new Feature(new Name("Dimmer"));
        group.Features.Add(feature);
        type.AttributeDefinitions.FeatureGroups.Add(group);
        var body = new Geometry(new Name("Body"));
        type.Geometries.Add(body);
        var mode = new DmxMode(new Name("4 channel")) { Geometry = body };
        for (var i = 1; i <= 4; i++)
        {
            var attribute = new GdtfAttribute(new Name("Dimmer" + i), feature);
            type.AttributeDefinitions.Attributes.Add(attribute);
            var channel = new DmxChannel(body);
            channel.Offsets.Add(i);
            var logical = new LogicalChannel(attribute);
            logical.ChannelFunctions.Add(new ChannelFunction(attribute));
            channel.LogicalChannels.Add(logical);
            mode.Channels.Add(channel);
        }

        type.DmxModes.Add(mode);
        return new GdtfArchive(new GdtfDocument(type));
    }

    /// <summary>A small valid scene with one patched fixture.</summary>
    public static MvrArchive CreateSimple()
    {
        var archive = new MvrArchive(new MvrDocument("Test", "1.0"));
        var layer = new Layer("Light");
        archive.Document.Scene.Layers.Add(layer);
        layer.Children.Add(new Fixture("Par 1")
        {
            GdtfSpec = archive.AddGdtf(CreateGdtf()),
            GdtfMode = "4 channel",
            FixtureId = "101",
            Addresses = { new Address(DmxAddress.FromUniverse(2, 10)) },
            Matrix = MvrMatrix.CreateTranslation(1000, 2000, 5000)
        });
        return archive;
    }

    /// <summary>A valid scene that uses every node and attribute of the format.</summary>
    public static MvrArchive CreateFull()
    {
        var archive = new MvrArchive(new MvrDocument("Test & Co", "1.0"));
        archive.AddGdtf(CreateGdtf());
        foreach (var file in new[] { "truss.glb", "deck.3ds", "movie.mov", "gobo.png" }) archive.Resources[file] = [1, 2, 3];
        var document = archive.Document;
        document.UserData.Add(new UserData("Test", "2") { Content = { new XElement("Entry", new XAttribute("key", "a"), "value") } });

        var scene = document.Scene;
        var mvrClass = new MvrClass("Spots");
        scene.Classes.Add(mvrClass);
        var position = new Position("LX1");
        scene.Positions.Add(position);
        var part = new Symdef("Part") { Geometries = { new Geometry3D("truss.glb") { Matrix = MvrMatrix.CreateTranslation(1, 2, 3) } } };
        var symdef = new Symdef("Truss") { Geometries = { new Symbol(part), new Geometry3D("truss.glb") } };
        scene.Symdefs.Add(part);
        scene.Symdefs.Add(symdef);
        var definition = new MappingDefinition("View")
        {
            SizeX = 1920, SizeY = 1080, Source = new MediaSource(MediaSourceType.File, "movie.mov", "Display"), ScaleHandling = ScaleHandling.KeepSizeCenter
        };
        scene.MappingDefinitions.Add(definition);

        var layer = new Layer("Stage") { Matrix = MvrMatrix.CreateTranslation(0, 0, 1200.5) };
        scene.Layers.Add(layer);
        var focus = new FocusPoint("Center") { Class = mvrClass, Geometries = { new Geometry3D("deck") } };
        layer.Children.Add(focus);

        var fixture = new Fixture("Spot")
        {
            Matrix = new MvrMatrix(0, 1, 0, -1, 0, 0, 0, 0, 1, 6020.9392, 2838.588955, 4978.134459),
            Class = mvrClass, Position = position, Focus = focus, GdtfSpec = GdtfName, GdtfMode = "4 channel",
            CastShadow = true, DmxInvertPan = true, DmxInvertTilt = true, Function = "Key", FixtureId = "A1", FixtureIdNumeric = 1,
            UnitNumber = 3, CustomId = 7, CustomIdType = CustomIdType.Effect, Color = new ColorCIE(0.3127f, 0.329f, 100f),
            Gobo = new Gobo("gobo.png", 32.5),
            Addresses = { new Address(new DmxAddress(45)), new Address(DmxAddress.FromUniverse(3, 1), 1) },
            Networks =
            {
                new Network("ethernet_1") { IPv4 = IPAddress.Parse("192.168.11.5"), SubnetMask = IPAddress.Parse("255.255.0.0") },
                new Network("wireless_1") { IPv6 = IPAddress.Parse("2001:db8:85a3::8a2e:370:7344"), Dhcp = true, HostName = "spot" }
            },
            Protocols = { new Protocol("Art-Net") { Transmission = Transmission.Unicast, Version = "4" }, new Protocol("NDI") { Name = "NDI 1", Geometry = "NetworkInOut_3" } },
            Alignments = { new Alignment { Geometry = "Beam", Up = Vector3.UnitY, Direction = Vector3.UnitX } },
            CustomCommands = { "Body_Pan,f 50" },
            Overwrites = { new Overwrite("Universal Wheel 1.Slot 1", "Wheel 1.Slot"), new Overwrite("Universal Filter 1") },
            Mappings = { new Mapping(definition) { OffsetX = 10, OffsetY = 11, SizeX = 5, SizeY = 6, Rotation = 45.5 } }
        };
        fixture.Children.Add(new Fixture("Attachment") { ChildPosition = "Base.Yoke.Head", Multipatch = fixture });

        var group = new GroupObject("Rig") { Matrix = MvrMatrix.CreateTranslation(0, 100, 0), Class = mvrClass };
        layer.Children.Add(group);
        group.Children.Add(fixture);
        var truss = new Truss("T1") { Position = position, Function = "Main", ChildPosition = "Base", FixtureId = "T1", Geometries = { new Symbol(symdef) } };
        group.Children.Add(truss);
        truss.Connections.Add(new Connection("Input", fixture, "Output1"));
        group.Children.Add(new Models.Support("Hoist") { Position = position, Function = "Lift", ChainLength = 12.75, Geometries = { new Geometry3D("truss.glb") } });
        layer.Children.Add(new SceneObject("Deck") { Geometries = { new Geometry3D("deck.3ds") }, CustomId = 2 });
        layer.Children.Add(new VideoScreen("LED") { Function = "Wall", Sources = { new MediaSource(MediaSourceType.NDI, "Stream", "Display") } });
        layer.Children.Add(new Projector("Beamer")
        {
            Projections = { new Projection { Sources = { new MediaSource(MediaSourceType.File, "movie.mov", "Beam") }, ScaleHandling = ScaleHandling.ScaleIgnoreRatio } }
        });
        return archive;
    }

    public static MvrArchive SaveAndLoad(MvrArchive archive)
    {
        var result = MvrArchive.Load(new MemoryStream(archive.ToArray()));
        Assert.Empty(result.Diagnostics);
        return result.Archive;
    }
}
