using System;
using System.Collections.Generic;
using System.Net;
using System.Numerics;
using GDTFSharp.Types;

namespace MVRSharp.Models
{
    /// <summary>DMX start address of one DMX break.</summary>
    public sealed class Address : MvrElement
    {
        /// <summary>
        /// The DMX break, starting at 0. GDTF numbers its breaks from 1, so break 0 here is <c>DMXBreak</c> 1 of the DMX mode.
        /// </summary>
        public int Break { get; set; }

        /// <summary>The start address. Applications write 0 for objects that are not patched, see <see cref="IsPatched"/>.</summary>
        public DmxAddress DmxAddress { get; set; }

        /// <summary>True when the address is a real one, i.e. at least 1.</summary>
        public bool IsPatched => DmxAddress.Absolute > 0;

        public Address(DmxAddress dmxAddress, int dmxBreak = 0)
        {
            DmxAddress = dmxAddress;
            Break = dmxBreak;
        }

        public override string ToString() => IsPatched ? $"{Break}: {DmxAddress.Universe}.{DmxAddress.Address}" : $"{Break}: unpatched";
    }

    /// <summary>IP configuration of a network interface.</summary>
    public sealed class Network : MvrElement
    {
        /// <summary>Name of the wiring geometry in the GDTF, typically <c>ethernet_1</c> or <c>wireless_1</c>.</summary>
        public string Geometry { get; set; }

        public IPAddress? IPv4 { get; set; }
        public IPAddress? SubnetMask { get; set; }
        public IPAddress? IPv6 { get; set; }
        public bool Dhcp { get; set; }
        public string? HostName { get; set; }

        public Network(string geometry)
        {
            Geometry = geometry ?? throw new ArgumentNullException(nameof(geometry));
        }
    }

    /// <summary>How a <see cref="Protocol"/> is sent.</summary>
    public enum Transmission
    {
        Unicast,
        Multicast,
        Broadcast,
        Anycast
    }

    /// <summary>A network protocol used by a fixture.</summary>
    public sealed class Protocol : MvrElement
    {
        /// <summary>Name of the interface.</summary>
        public string Geometry { get; set; } = "NetworkInOut_1";

        /// <summary>Custom name, unique within the fixture.</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>
        /// The protocol. Predefined are <c>RDMNet</c>, <c>Art-Net</c>, <c>sACN</c>, <c>PosiStageNet</c>,
        /// <c>OpenSoundControl</c>, <c>CITP</c> and <c>NDI</c>; others are allowed.
        /// </summary>
        public string Type { get; set; }

        public string Version { get; set; } = string.Empty;

        /// <summary>The transmission mode, <c>null</c> when undefined.</summary>
        public Transmission? Transmission { get; set; }

        public Protocol(string type)
        {
            Type = type ?? throw new ArgumentNullException(nameof(type));
        }
    }

    /// <summary>Aligns a beam geometry of the GDTF.</summary>
    public sealed class Alignment : MvrElement
    {
        /// <summary>The beam geometry; <c>null</c> for the first beam in the kinematic chain.</summary>
        public string? Geometry { get; set; }

        public Vector3 Up { get; set; } = Vector3.UnitZ;
        public Vector3 Direction { get; set; } = -Vector3.UnitZ;
    }

    /// <summary>Replaces a wheel slot, emitter or filter by one of <c>Universal.gdtt</c>.</summary>
    public sealed class Overwrite : MvrElement
    {
        /// <summary>Node path in the universal GDTF template.</summary>
        public string Universal { get; set; }

        /// <summary>Node path in the fixture's GDTF. Empty: placed in front of all beams.</summary>
        public string Target { get; set; }

        public Overwrite(string universal, string target = "")
        {
            Universal = universal ?? throw new ArgumentNullException(nameof(universal));
            Target = target ?? throw new ArgumentNullException(nameof(target));
        }
    }

    /// <summary>An electrical or data connection to another object.</summary>
    public sealed class Connection : MvrElement
    {
        /// <summary>Path of the wiring geometry in this object's GDTF.</summary>
        public string Own { get; set; }

        /// <summary>Path of the wiring geometry in the other object's GDTF.</summary>
        public string Other { get; set; }

        public MvrReference<MvrObject> ToObject { get; set; }

        public Connection(string own, MvrReference<MvrObject> toObject, string other)
        {
            Own = own ?? throw new ArgumentNullException(nameof(own));
            ToObject = toObject ?? throw new ArgumentNullException(nameof(toObject));
            Other = other ?? throw new ArgumentNullException(nameof(other));
        }
    }

    /// <summary>The part of a <see cref="MappingDefinition"/> a fixture shows. Translation is applied before rotation.</summary>
    public sealed class Mapping : MvrElement
    {
        public MvrReference<MappingDefinition> Definition { get; set; }

        /// <summary>X offset in pixels from the top left corner of the source (<c>ux</c>).</summary>
        public int? OffsetX { get; set; }

        /// <summary>Y offset in pixels from the top left corner of the source (<c>uy</c>).</summary>
        public int? OffsetY { get; set; }

        /// <summary>Width in pixels (<c>ox</c>).</summary>
        public int? SizeX { get; set; }

        /// <summary>Height in pixels (<c>oy</c>).</summary>
        public int? SizeY { get; set; }

        /// <summary>Counter-clockwise rotation in degrees around the middle of the rectangle (<c>rz</c>).</summary>
        public double? Rotation { get; set; }

        public Mapping(MvrReference<MappingDefinition> definition)
        {
            Definition = definition ?? throw new ArgumentNullException(nameof(definition));
        }
    }

    public sealed class Gobo : MvrElement
    {
        /// <summary>The image, as a file name.</summary>
        public string FileName { get; set; }

        /// <summary>Rotation in degrees.</summary>
        public double Rotation { get; set; }

        public Gobo(string fileName, double rotation = 0)
        {
            FileName = fileName ?? throw new ArgumentNullException(nameof(fileName));
            Rotation = rotation;
        }
    }

    /// <summary>Where the media of a <see cref="MediaSource"/> comes from.</summary>
    public enum MediaSourceType
    {
        /// <summary>A file in the archive.</summary>
        File,

        /// <summary>An NDI stream.</summary>
        NDI,

        /// <summary>A CITP stream.</summary>
        CITP,

        /// <summary>A capture device.</summary>
        CaptureDevice
    }

    /// <summary>MVR <c>Source</c>: a video source.</summary>
    public sealed class MediaSource : MvrElement
    {
        public MediaSourceType Type { get; set; }

        /// <summary>File name, stream name or device name, depending on <see cref="Type"/>.</summary>
        public string Value { get; set; }

        /// <summary>The display or beam geometry in the GDTF that shows the source.</summary>
        public string LinkedGeometry { get; set; }

        public MediaSource(MediaSourceType type, string value, string linkedGeometry = "")
        {
            Type = type;
            Value = value ?? throw new ArgumentNullException(nameof(value));
            LinkedGeometry = linkedGeometry ?? throw new ArgumentNullException(nameof(linkedGeometry));
        }
    }

    /// <summary>How a source is scaled to its target (<c>ScaleHandeling</c> in the format).</summary>
    public enum ScaleHandling
    {
        ScaleKeepRatio,
        ScaleIgnoreRatio,
        KeepSizeCenter
    }

    /// <summary>A projection of a <see cref="Projector"/>.</summary>
    public sealed class Projection : MvrElement
    {
        public IList<MediaSource> Sources { get; } = new List<MediaSource>();
        public ScaleHandling ScaleHandling { get; set; }
    }
}
