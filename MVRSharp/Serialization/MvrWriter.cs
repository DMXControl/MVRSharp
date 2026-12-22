using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using GDTFSharp.Types;
using MVRSharp.Models;
using MVRSharp.Types;

namespace MVRSharp.Serialization
{
    /// <summary>Writes an <see cref="MvrDocument"/> as <c>GeneralSceneDescription.xml</c>, always as <see cref="MvrDocument.CurrentVersion"/>.</summary>
    public static class MvrWriter
    {
        // The official schema prescribes the order for most objects. It differs between the types.
        private static readonly string[] FixtureOrder =
        {
            "Matrix", "Classing", "GDTFSpec", "GDTFMode", "Focus", "CastShadow", "DMXInvertPan", "DMXInvertTilt", "Position",
            "Function", "FixtureID", "FixtureIDNumeric", "FixtureTypeId", "UnitNumber", "ChildPosition", "Addresses", "Protocols",
            "Alignments", "CustomCommands", "Overwrites", "Connections", "Color", "CustomIdType", "CustomId", "Mappings", "Gobo", "ChildList"
        };

        private static readonly string[] SceneObjectOrder =
        {
            "Matrix", "Classing", "Geometries", "GDTFSpec", "GDTFMode", "CastShadow", "Addresses", "Alignments", "CustomCommands",
            "Overwrites", "Connections", "FixtureID", "FixtureIDNumeric", "FixtureTypeId", "UnitNumber", "CustomId", "CustomIdType", "ChildList"
        };

        private static readonly string[] TrussOrder =
        {
            "Matrix", "Classing", "Position", "Geometries", "Function", "GDTFSpec", "GDTFMode", "CastShadow", "Addresses", "Alignments",
            "CustomCommands", "Overwrites", "Connections", "ChildPosition", "ChildList", "FixtureID", "FixtureIDNumeric", "FixtureTypeId",
            "UnitNumber", "CustomIdType", "CustomId"
        };

        private static readonly string[] SupportOrder =
        {
            "Matrix", "Classing", "Position", "Geometries", "Function", "ChainLength", "GDTFSpec", "GDTFMode", "CastShadow", "Addresses",
            "Alignments", "CustomCommands", "Overwrites", "Connections", "FixtureID", "FixtureIDNumeric", "FixtureTypeId", "UnitNumber",
            "CustomIdType", "CustomId", "ChildList"
        };

        private static readonly string[] VideoScreenOrder =
        {
            "Matrix", "Classing", "Geometries", "Sources", "Function", "GDTFSpec", "GDTFMode", "CastShadow", "Addresses", "Alignments",
            "CustomCommands", "Overwrites", "Connections", "ChildList", "FixtureID", "FixtureIDNumeric", "FixtureTypeId", "UnitNumber",
            "CustomIdType", "CustomId"
        };

        private static readonly string[] ProjectorOrder =
        {
            "Matrix", "Classing", "Geometries", "Projections", "GDTFSpec", "GDTFMode", "CastShadow", "Addresses", "Alignments",
            "CustomCommands", "Overwrites", "Connections", "ChildList", "FixtureID", "FixtureIDNumeric", "FixtureTypeId", "UnitNumber",
            "CustomIdType", "CustomId"
        };

        public static XDocument ToXDocument(MvrDocument document)
        {
            if (document == null) throw new ArgumentNullException(nameof(document));
            var root = new NodeWriter("GeneralSceneDescription")
                .Attribute("verMajor", GdtfFormat.FormatInt(MvrDocument.CurrentVersion.Major))
                .Attribute("verMinor", GdtfFormat.FormatInt(MvrDocument.CurrentVersion.Minor))
                .Attribute("provider", document.Provider)
                .Attribute("providerVersion", document.ProviderVersion)
                .List("UserData", document.UserData.Select(WriteUserData))
                .Child(WriteScene(document.Scene));
            return new XDocument(new XDeclaration("1.0", "UTF-8", null), root.Finish(document, new[] { "UserData", "Scene" }));
        }

        public static void Write(MvrDocument document, Stream stream, bool indent = true)
        {
            var settings = new XmlWriterSettings
            {
                Encoding = new UTF8Encoding(false),
                Indent = indent,
                IndentChars = "  ",
                CloseOutput = false
            };
            using var writer = XmlWriter.Create(stream, settings);
            ToXDocument(document).Save(writer);
        }

        public static string WriteToString(MvrDocument document, bool indent = true)
        {
            using var stream = new MemoryStream();
            Write(document, stream, indent);
            return Encoding.UTF8.GetString(stream.ToArray());
        }

        private static XElement WriteUserData(UserData data)
        {
            var writer = new NodeWriter("Data").Attribute("provider", data.Provider).Attribute("ver", data.Version);
            foreach (var node in data.Content) writer.Element.Add(node); // LINQ to XML clones nodes that already have a parent
            return writer.Finish(data);
        }

        private static XElement WriteScene(Scene scene)
        {
            var auxData = scene.Classes.Select(c => new NodeWriter("Class").Node(c).Finish(c))
                .Concat(scene.Symdefs.Select(s => new NodeWriter("Symdef").Node(s)
                    .List("ChildList", WriteGeometries(s.Geometries), always: true).Finish(s)))
                .Concat(scene.Positions.Select(p => new NodeWriter("Position").Node(p).Finish(p)))
                .Concat(scene.MappingDefinitions.Select(WriteMappingDefinition));
            var layers = scene.Layers.Select(l => new NodeWriter("Layer").Node(l)
                .Matrix(l.Matrix)
                .List("ChildList", l.Children.Select(WriteObject))
                .Finish(l, new[] { "Matrix", "ChildList" }));
            return new NodeWriter("Scene").List("AUXData", auxData).List("Layers", layers, always: true)
                .Finish(scene, new[] { "AUXData", "Layers" });
        }

        private static XElement WriteMappingDefinition(MappingDefinition definition) =>
            new NodeWriter("MappingDefinition").Node(definition)
                .Int("SizeX", definition.SizeX)
                .Int("SizeY", definition.SizeY)
                .Child(definition.Source == null ? null : WriteSource(definition.Source))
                .Child(WriteScaleHandling(definition.ScaleHandling))
                .Finish(definition, new[] { "SizeX", "SizeY", "Source", "ScaleHandeling" });

        // ---- Objects ----------------------------------------------------------------------------------------------

        private static XElement WriteObject(MvrObject source)
        {
            var writer = new NodeWriter(source.GetType().Name).Node(source)
                .Matrix(source.Matrix)
                .Reference("Classing", source.Class);
            switch (source)
            {
                case GroupObject group:
                    return writer.List("ChildList", group.Children.Select(WriteObject), always: true)
                        .Finish(group, new[] { "Matrix", "Classing", "ChildList" });
                case FocusPoint focus:
                    return writer.List("Geometries", WriteGeometries(focus.Geometries), always: true)
                        .Finish(focus, new[] { "Matrix", "Classing", "Geometries" });
                case Fixture fixture:
                    WriteParametric(writer, fixture)
                        .Reference("Focus", fixture.Focus)
                        .Reference("Position", fixture.Position)
                        .Child("DMXInvertPan", fixture.DmxInvertPan ? "true" : null)
                        .Child("DMXInvertTilt", fixture.DmxInvertTilt ? "true" : null)
                        .Child("Function", fixture.Function)
                        .Child("ChildPosition", fixture.ChildPosition)
                        .Child("Color", fixture.Color?.ToString())
                        .List("Protocols", fixture.Protocols.Select(WriteProtocol))
                        .List("Mappings", fixture.Mappings.Select(WriteMapping))
                        .Child(fixture.Gobo == null ? null : WriteGobo(fixture.Gobo));
                    return writer.Finish(fixture, FixtureOrder, ("FixtureID", ""), ("UnitNumber", "0"));
                case Truss truss:
                    WriteParametric(writer, truss)
                        .Reference("Position", truss.Position)
                        .Child("Function", truss.Function)
                        .Child("ChildPosition", truss.ChildPosition);
                    return writer.Finish(truss, TrussOrder, ("FixtureID", ""));
                case Support support:
                    WriteParametric(writer, support)
                        .Reference("Position", support.Position)
                        .Child("Function", support.Function)
                        .Child("ChainLength", MvrFormat.FormatDouble(support.ChainLength));
                    return writer.Finish(support, SupportOrder, ("FixtureID", ""));
                case VideoScreen screen:
                    WriteParametric(writer, screen)
                        .Child("Function", screen.Function)
                        .List("Sources", screen.Sources.Select(WriteSource));
                    return writer.Finish(screen, VideoScreenOrder, ("FixtureID", ""));
                case Projector projector:
                    WriteParametric(writer, projector)
                        .List("Projections", projector.Projections.Select(WriteProjection), always: true);
                    return writer.Finish(projector, ProjectorOrder, ("FixtureID", ""));
                default:
                    return WriteParametric(writer, (SceneObject)source).Finish(source, SceneObjectOrder);
            }
        }

        private static NodeWriter WriteParametric(NodeWriter writer, ParametricObject source)
        {
            if (source.Multipatch != null) writer.Attribute("multipatch", MvrFormat.FormatUuid(source.Multipatch.Uuid));
            if (source.OwnGeometries is { } geometries) writer.List("Geometries", WriteGeometries(geometries), always: true);
            var numericId = source.FixtureIdNumeric ??
                            (GdtfFormat.TryParseInt(source.FixtureId, out var parsed) && parsed >= 0 ? parsed : (int?)null);
            return writer
                .Child("GDTFSpec", source.GdtfSpec)
                .Child("GDTFMode", source.GdtfMode)
                .Child("CastShadow", source.CastShadow is { } castShadow ? MvrFormat.FormatBool(castShadow) : null)
                .List("Addresses", source.Addresses.Select(WriteAddress).Concat(source.Networks.Select(WriteNetwork)))
                .List("Alignments", source.Alignments.Select(WriteAlignment))
                .List("CustomCommands", source.CustomCommands.Select(c => new XElement("CustomCommand", c)))
                .List("Overwrites", source.Overwrites.Select(o => new NodeWriter("Overwrite")
                    .Attribute("universal", o.Universal).Attribute("target", o.Target.Length == 0 ? null : o.Target).Finish(o)))
                .List("Connections", source.Connections.Select(c => new NodeWriter("Connection")
                    .Attribute("own", c.Own).Attribute("toObject", MvrFormat.FormatUuid(c.ToObject.Uuid)).Attribute("other", c.Other).Finish(c)))
                .Child("FixtureID", source.FixtureId.Length == 0 ? null : source.FixtureId)
                .Int("FixtureIDNumeric", numericId)
                .Int("FixtureTypeId", source.FixtureTypeId)
                .Int("UnitNumber", source.UnitNumber)
                .Int("CustomId", source.CustomId)
                .Int("CustomIdType", (int?)source.CustomIdType)
                .List("ChildList", source.Children.Select(WriteObject));
        }

        // ---- Parts ------------------------------------------------------------------------------------------------

        private static IEnumerable<XElement> WriteGeometries(IEnumerable<SceneGeometry> geometries) =>
            geometries.OrderBy(g => g is Symbol).Select(geometry =>
            {
                var writer = geometry is Symbol symbol
                    ? new NodeWriter("Symbol").Attribute("uuid", MvrFormat.FormatUuid(symbol.Uuid)).Attribute("symdef", MvrFormat.FormatUuid(symbol.Symdef.Uuid))
                    : new NodeWriter("Geometry3D").Attribute("fileName", ((Geometry3D)geometry).FileName);
                return writer.Matrix(geometry.Matrix).Finish(geometry);
            });

        private static XElement WriteAddress(Address address)
        {
            var writer = new NodeWriter("Address").Attribute("break", GdtfFormat.FormatInt(address.Break));
            writer.Element.Add(address.DmxAddress.ToString());
            return writer.Finish(address);
        }

        private static XElement WriteNetwork(Network network) => new NodeWriter("Network")
            .Attribute("geometry", network.Geometry)
            .Attribute("ipv4", network.IPv4?.ToString())
            .Attribute("subnetmask", network.SubnetMask?.ToString())
            .Attribute("ipv6", network.IPv6?.ToString())
            .Attribute("dhcp", network.Dhcp ? "on" : null)
            .Attribute("hostname", network.HostName)
            .Finish(network);

        private static XElement WriteProtocol(Protocol protocol) => new NodeWriter("Protocol")
            .Attribute("geometry", protocol.Geometry)
            .Attribute("name", protocol.Name.Length == 0 ? null : protocol.Name)
            .Attribute("type", protocol.Type)
            .Attribute("version", protocol.Version.Length == 0 ? null : protocol.Version)
            .Attribute("transmission", protocol.Transmission?.ToString())
            .Finish(protocol);

        private static XElement WriteAlignment(Alignment alignment) => new NodeWriter("Alignment")
            .Attribute("geometry", alignment.Geometry)
            .Attribute("up", GdtfFormat.FormatVector3(alignment.Up))
            .Attribute("direction", GdtfFormat.FormatVector3(alignment.Direction))
            .Finish(alignment);

        private static XElement WriteMapping(Mapping mapping) => new NodeWriter("Mapping")
            .Attribute("linkedDef", MvrFormat.FormatUuid(mapping.Definition.Uuid))
            .Int("ux", mapping.OffsetX)
            .Int("uy", mapping.OffsetY)
            .Int("ox", mapping.SizeX)
            .Int("oy", mapping.SizeY)
            .Child("rz", mapping.Rotation is { } rotation ? MvrFormat.FormatDouble(rotation) : null)
            .Finish(mapping, new[] { "ux", "uy", "ox", "oy", "rz" });

        private static XElement WriteGobo(Gobo gobo)
        {
            var writer = new NodeWriter("Gobo").Attribute("rotation", MvrFormat.FormatDouble(gobo.Rotation));
            writer.Element.Add(gobo.FileName);
            return writer.Finish(gobo);
        }

        private static XElement WriteSource(MediaSource source)
        {
            var writer = new NodeWriter("Source").Attribute("linkedGeometry", source.LinkedGeometry).Attribute("type", source.Type.ToString());
            writer.Element.Add(source.Value);
            return writer.Finish(source);
        }

        private static XElement WriteProjection(Projection projection)
        {
            var writer = new NodeWriter("Projection");
            foreach (var source in projection.Sources) writer.Child(WriteSource(source));
            return writer.Child(WriteScaleHandling(projection.ScaleHandling)).Finish(projection, new[] { "Source", "ScaleHandeling" });
        }

        private static XElement? WriteScaleHandling(ScaleHandling value) =>
            value == ScaleHandling.ScaleKeepRatio ? null : new XElement("ScaleHandeling", value.ToString());
    }
}
