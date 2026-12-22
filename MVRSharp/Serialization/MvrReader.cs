using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Numerics;
using System.Xml;
using System.Xml.Linq;
using GDTFSharp.Types;
using MVRSharp.Models;
using MVRSharp.Types;

namespace MVRSharp.Serialization
{
    /// <summary>The result of reading a <c>GeneralSceneDescription.xml</c>.</summary>
    public sealed class MvrReadResult
    {
        public MvrDocument Document { get; }

        /// <summary>Problems found while reading.</summary>
        public IReadOnlyList<MvrDiagnostic> Diagnostics { get; }

        public bool HasErrors => Diagnostics.Any(d => d.Severity == MvrDiagnosticSeverity.Error);

        public MvrReadResult(MvrDocument document, IReadOnlyList<MvrDiagnostic> diagnostics)
        {
            Document = document;
            Diagnostics = diagnostics;
        }
    }

    /// <summary>Reads a <c>GeneralSceneDescription.xml</c> into an <see cref="MvrDocument"/>.</summary>
    public static class MvrReader
    {
        public static MvrReadResult Read(Stream xml, MvrReadOptions? options = null) =>
            Load(() => XDocument.Load(xml, LoadOptions.SetLineInfo), options);

        public static MvrReadResult Read(string xml, MvrReadOptions? options = null) =>
            Load(() => XDocument.Parse(xml, LoadOptions.SetLineInfo), options);

        private static MvrReadResult Load(Func<XDocument> load, MvrReadOptions? options)
        {
            try
            {
                return Read(load(), options);
            }
            catch (XmlException e)
            {
                throw new MvrReadException($"{MvrArchive.RootFileName} is not well-formed XML: {e.Message}", e);
            }
        }

        public static MvrReadResult Read(XDocument xml, MvrReadOptions? options = null)
        {
            var root = xml.Root;
            if (root == null || root.Name.LocalName != "GeneralSceneDescription")
                throw new MvrReadException($"Expected root element 'GeneralSceneDescription' but found '{root?.Name.LocalName}'.");

            var context = new MvrReadContext(options);
            var reader = new NodeReader(root, context);
            var major = reader.Attribute<int>("verMajor", MvrFormat.TryParseInt);
            var minor = reader.Attribute<int>("verMinor", MvrFormat.TryParseInt);
            if (major == null || minor == null) context.Error("The MVR version is missing.", root);
            var document = new MvrDocument(reader.Attribute("provider") ?? "", reader.Attribute("providerVersion") ?? "")
            {
                Version = new Version(Math.Max(major ?? 1, 0), Math.Max(minor ?? 0, 0))
            };
            if (document.Version > MvrDocument.CurrentVersion)
                context.Warning($"MVR {document.Version} is newer than the supported version {MvrDocument.CurrentVersion}.", root);

            reader.ReadList("UserData", "Data", document.UserData, e => ReadUserData(e, context));
            var scene = reader.Child("Scene");
            if (scene == null) context.Error("The Scene is missing.", root);
            else ReadScene(scene, document.Scene, context);
            reader.Finish(document);

            context.Complete();
            return new MvrReadResult(document, context.Diagnostics);
        }

        private static UserData ReadUserData(XElement element, MvrReadContext context)
        {
            var reader = new NodeReader(element, context);
            var data = new UserData(reader.RequiredAttribute("provider"), reader.Attribute("ver") ?? "1");
            foreach (var attribute in element.Attributes().Where(a => a.Name != "provider" && a.Name != "ver"))
                data.UnknownAttributes.Add(new XAttribute(attribute));
            foreach (var node in element.Nodes())
            {
                switch (node)
                {
                    case XElement e:
                        data.Content.Add(new XElement(e));
                        break;
                    case XCData cdata:
                        data.Content.Add(new XCData(cdata));
                        break;
                    case XText text:
                        data.Content.Add(new XText(text));
                        break;
                }
            }

            return data;
        }

        private static void ReadScene(XElement element, Scene scene, MvrReadContext context)
        {
            var reader = new NodeReader(element, context);
            reader.ReadList("AUXData", "Class", scene.Classes, e => ReadNode(e, context, (name, uuid) => new MvrClass(name, uuid)));
            reader.ReadList("AUXData", "Position", scene.Positions, e => ReadNode(e, context, (name, uuid) => new Position(name, uuid)));
            reader.ReadList("AUXData", "Symdef", scene.Symdefs, e => ReadNode(e, context, (name, uuid) => new Symdef(name, uuid),
                (r, symdef) => ReadGeometries(r, "ChildList", symdef.Geometries)));
            reader.ReadList("AUXData", "MappingDefinition", scene.MappingDefinitions, e =>
                ReadNode(e, context, (name, uuid) => new MappingDefinition(name, uuid), (r, definition) =>
                {
                    definition.SizeX = r.Int("SizeX") ?? 0;
                    definition.SizeY = r.Int("SizeY") ?? 0;
                    if (r.Child("Source") is { } source) definition.Source = ReadSource(source, context);
                    definition.ScaleHandling = ReadScaleHandling(r);
                }));
            reader.ReadList("Layers", "Layer", scene.Layers, e =>
                ReadNode(e, context, (name, uuid) => new Layer(name, uuid), (r, layer) =>
                {
                    layer.Matrix = r.Matrix();
                    ReadChildren(r, layer.Children);
                }));
            reader.Finish(scene);
        }

        private static T ReadNode<T>(XElement element, MvrReadContext context, Func<string, Guid?, T> create, Action<NodeReader, T>? read = null)
            where T : MvrNode
        {
            var reader = new NodeReader(element, context);
            var node = create(reader.Attribute("name") ?? "", reader.Uuid());
            context.Register(node, element);
            read?.Invoke(reader, node);
            return reader.Finish(node);
        }

        // ---- Objects ----------------------------------------------------------------------------------------------

        private static bool IsObject(string name)
        {
            switch (name)
            {
                case "SceneObject":
                case "GroupObject":
                case "FocusPoint":
                case "Fixture":
                case "Support":
                case "Truss":
                case "VideoScreen":
                case "Projector":
                    return true;
                default:
                    return false;
            }
        }

        private static void ReadChildren(NodeReader reader, MvrObjectCollection children)
        {
            foreach (var element in reader.Items("ChildList", IsObject)) children.Add(ReadObject(element, reader.Context));
        }

        private static MvrObject ReadObject(XElement element, MvrReadContext context)
        {
            switch (element.Name.LocalName)
            {
                case "GroupObject":
                    return ReadNode(element, context, (name, uuid) => new GroupObject(name, uuid), (r, group) =>
                    {
                        ReadBase(r, group);
                        ReadChildren(r, group.Children);
                    });
                case "FocusPoint":
                    return ReadNode(element, context, (name, uuid) => new FocusPoint(name, uuid), (r, focus) =>
                    {
                        ReadBase(r, focus);
                        ReadGeometries(r, "Geometries", focus.Geometries);
                    });
                case "Fixture":
                    return ReadNode(element, context, (name, uuid) => new Fixture(name, uuid), ReadFixture);
                case "Truss":
                    return ReadNode(element, context, (name, uuid) => new Truss(name, uuid), (r, truss) =>
                    {
                        ReadParametric(r, truss);
                        truss.Position = r.Reference<Position>("Position");
                        truss.Function = r.Text("Function");
                        truss.ChildPosition = r.Text("ChildPosition");
                    });
                case "Support":
                    return ReadNode(element, context, (name, uuid) => new Support(name, uuid), (r, support) =>
                    {
                        ReadParametric(r, support);
                        support.Position = r.Reference<Position>("Position");
                        support.Function = r.Text("Function");
                        support.ChainLength = r.Value<double>("ChainLength", MvrFormat.TryParseDouble) ?? 0;
                    });
                case "VideoScreen":
                    return ReadNode(element, context, (name, uuid) => new VideoScreen(name, uuid), (r, screen) =>
                    {
                        ReadParametric(r, screen);
                        screen.Function = r.Text("Function");
                        r.ReadList("Sources", "Source", screen.Sources, e => ReadSource(e, context));
                    });
                case "Projector":
                    return ReadNode(element, context, (name, uuid) => new Projector(name, uuid), (r, projector) =>
                    {
                        ReadParametric(r, projector);
                        r.ReadList("Projections", "Projection", projector.Projections, e => ReadProjection(e, context));
                    });
                default:
                    return ReadNode(element, context, (name, uuid) => new SceneObject(name, uuid), ReadParametric);
            }
        }

        private static void ReadBase(NodeReader reader, MvrObject target)
        {
            target.Matrix = reader.Matrix();
            target.Class = reader.Reference<MvrClass>("Classing");
        }

        private static void ReadParametric(NodeReader reader, ParametricObject target)
        {
            var context = reader.Context;
            ReadBase(reader, target);
            if (target.OwnGeometries is { } geometries) ReadGeometries(reader, "Geometries", geometries);
            target.Multipatch = reader.ReferenceAttribute<MvrObject>("multipatch");
            target.GdtfSpec = reader.Text("GDTFSpec");
            target.GdtfMode = reader.Text("GDTFMode");
            target.CastShadow = reader.Value<bool>("CastShadow", MvrFormat.TryParseBool);
            reader.ReadList("Addresses", "Network", target.Networks, e => ReadNetwork(e, context));
            foreach (var element in reader.Items("Addresses", "Address"))
            {
                if (ReadAddress(element, context) is { } address) target.Addresses.Add(address);
            }

            reader.ReadList("Alignments", "Alignment", target.Alignments, e => ReadAlignment(e, context));
            reader.ReadList("CustomCommands", "CustomCommand", target.CustomCommands, e => e.Value);
            reader.ReadList("Overwrites", "Overwrite", target.Overwrites, e =>
            {
                var r = new NodeReader(e, context);
                return r.Finish(new Overwrite(r.RequiredAttribute("universal"), r.Attribute("target") ?? ""));
            });
            reader.ReadList("Connections", "Connection", target.Connections, e =>
            {
                var r = new NodeReader(e, context);
                var toObject = r.ReferenceAttribute<MvrObject>("toObject");
                if (toObject == null) context.Error("The connection has no target object.", e);
                return r.Finish(new Connection(r.RequiredAttribute("own"), toObject ?? new MvrReference<MvrObject>(Guid.Empty), r.RequiredAttribute("other")));
            });
            target.FixtureId = reader.Text("FixtureID") ?? "";
            target.FixtureIdNumeric = reader.Int("FixtureIDNumeric");
            target.FixtureTypeId = reader.Int("FixtureTypeId");
            target.UnitNumber = reader.Int("UnitNumber");
            target.CustomId = reader.Int("CustomId");
            target.CustomIdType = (CustomIdType?)reader.Int("CustomIdType");
            ReadChildren(reader, target.Children);
        }

        private static void ReadFixture(NodeReader reader, Fixture fixture)
        {
            var context = reader.Context;
            ReadParametric(reader, fixture);
            fixture.Focus = reader.Reference<FocusPoint>("Focus");
            fixture.Position = reader.Reference<Position>("Position");
            fixture.DmxInvertPan = reader.Value<bool>("DMXInvertPan", MvrFormat.TryParseBool) ?? false;
            fixture.DmxInvertTilt = reader.Value<bool>("DMXInvertTilt", MvrFormat.TryParseBool) ?? false;
            fixture.Function = reader.Text("Function");
            fixture.ChildPosition = reader.Text("ChildPosition");
            fixture.Color = reader.Value<ColorCIE>("Color", ColorCIE.TryParse);
            reader.ReadList("Protocols", "Protocol", fixture.Protocols, e => ReadProtocol(e, context));
            reader.ReadList("Mappings", "Mapping", fixture.Mappings, e => ReadMapping(e, context));
            if (reader.Child("Gobo") is { } gobo)
            {
                var r = new NodeReader(gobo, context);
                fixture.Gobo = r.Finish(new Gobo(gobo.Value, r.Attribute<double>("rotation", MvrFormat.TryParseDouble) ?? 0));
            }
        }

        // ---- Parts ------------------------------------------------------------------------------------------------

        private static void ReadGeometries(NodeReader reader, string container, IList<SceneGeometry> target)
        {
            var context = reader.Context;
            foreach (var element in reader.Items(container, name => name == "Geometry3D" || name == "Symbol"))
            {
                var r = new NodeReader(element, context);
                SceneGeometry geometry;
                if (element.Name.LocalName == "Geometry3D")
                {
                    geometry = new Geometry3D(r.RequiredAttribute("fileName"));
                }
                else
                {
                    var symdef = r.ReferenceAttribute<Symdef>("symdef");
                    if (symdef == null) context.Error("The symbol has no definition.", element);
                    geometry = new Symbol(symdef ?? new MvrReference<Symdef>(Guid.Empty), r.Uuid());
                }

                geometry.Matrix = r.Matrix();
                target.Add(r.Finish(geometry));
            }
        }

        private static Address? ReadAddress(XElement element, MvrReadContext context)
        {
            var reader = new NodeReader(element, context);
            if (string.IsNullOrWhiteSpace(element.Value)) return null;
            if (!DmxAddress.TryParse(element.Value, out var dmxAddress))
            {
                context.Error($"'{element.Value}' is not a valid DMX address.", element);
                return null;
            }

            return reader.Finish(new Address(dmxAddress, reader.Attribute<int>("break", MvrFormat.TryParseInt) ?? 0));
        }

        private static Network ReadNetwork(XElement element, MvrReadContext context)
        {
            var reader = new NodeReader(element, context);
            // "Interface" is the name used by the example in the spec.
            var geometry = reader.Attribute("geometry") ?? reader.Attribute("Interface") ?? reader.RequiredAttribute("geometry");
            return reader.Finish(new Network(geometry)
            {
                IPv4 = Address("ipv4", MvrFormat.TryParseIPv4),
                SubnetMask = Address("subnetmask", MvrFormat.TryParseIPv4),
                IPv6 = Address("ipv6", MvrFormat.TryParseIPv6),
                Dhcp = reader.Attribute<bool>("dhcp", MvrFormat.TryParseBool) ?? false,
                HostName = reader.Attribute("hostname")
            });

            IPAddress? Address(string name, NodeReader.Parser<IPAddress> parse)
            {
                var text = reader.Attribute(name);
                if (string.IsNullOrWhiteSpace(text)) return null;
                if (parse(text, out var address)) return address;
                context.Error($"'{text}' is not a valid address for '{name}'.", element);
                return null;
            }
        }

        private static Protocol ReadProtocol(XElement element, MvrReadContext context)
        {
            var reader = new NodeReader(element, context);
            var protocol = new Protocol(reader.Attribute("type") ?? "")
            {
                Name = reader.Attribute("name") ?? "",
                Version = reader.Attribute("version") ?? "",
                Transmission = reader.Attribute<Transmission>("transmission", TryParseTransmission)
            };
            if (reader.Attribute("geometry") is { } geometry) protocol.Geometry = geometry;
            return reader.Finish(protocol);
        }

        private static bool TryParseTransmission(string? text, out Transmission result) => GdtfFormat.TryParseEnum(text, out result);

        private static Alignment ReadAlignment(XElement element, MvrReadContext context)
        {
            var reader = new NodeReader(element, context);
            return reader.Finish(new Alignment
            {
                Geometry = reader.Attribute("geometry"),
                Up = reader.Attribute<Vector3>("up", GdtfFormat.TryParseVector3) ?? Vector3.UnitZ,
                Direction = reader.Attribute<Vector3>("direction", GdtfFormat.TryParseVector3) ?? -Vector3.UnitZ
            });
        }

        private static Mapping ReadMapping(XElement element, MvrReadContext context)
        {
            var reader = new NodeReader(element, context);
            var definition = reader.ReferenceAttribute<MappingDefinition>("linkedDef");
            if (definition == null) context.Error("The mapping has no definition.", element);
            return reader.Finish(new Mapping(definition ?? new MvrReference<MappingDefinition>(Guid.Empty))
            {
                OffsetX = reader.Int("ux"),
                OffsetY = reader.Int("uy"),
                SizeX = reader.Int("ox"),
                SizeY = reader.Int("oy"),
                Rotation = reader.Value<double>("rz", MvrFormat.TryParseDouble)
            });
        }

        private static MediaSource ReadSource(XElement element, MvrReadContext context)
        {
            var reader = new NodeReader(element, context);
            var type = reader.Attribute<MediaSourceType>("type", GdtfFormat.TryParseEnum);
            return reader.Finish(new MediaSource(type ?? MediaSourceType.File, element.Value, reader.Attribute("linkedGeometry") ?? ""));
        }

        private static Projection ReadProjection(XElement element, MvrReadContext context)
        {
            var reader = new NodeReader(element, context);
            var projection = new Projection { ScaleHandling = ReadScaleHandling(reader) };
            foreach (var source in element.Elements("Source"))
            {
                reader.Consume(source);
                projection.Sources.Add(ReadSource(source, context));
            }

            return reader.Finish(projection);
        }

        /// <summary>The spec defines the value as text, the official schema as an attribute named "Enum".</summary>
        private static ScaleHandling ReadScaleHandling(NodeReader reader)
        {
            var element = reader.Element.Element("ScaleHandeling");
            if (element?.Attribute("Enum") is { } attribute && GdtfFormat.TryParseEnum<ScaleHandling>(attribute.Value, out var value))
            {
                reader.Consume(element);
                return value;
            }

            return reader.Value<ScaleHandling>("ScaleHandeling", GdtfFormat.TryParseEnum) ?? ScaleHandling.ScaleKeepRatio;
        }
    }
}
