using System;
using System.Collections.Generic;
using GDTFSharp.Types;
using MVRSharp.Types;

namespace MVRSharp.Models
{
    /// <summary>An object of the scene, i.e. an entry of a <c>ChildList</c>.</summary>
    public abstract class MvrObject : MvrNode
    {
        /// <summary>Transform relative to the parent.</summary>
        public MvrMatrix Matrix { get; set; } = MvrMatrix.Identity;

        /// <summary>The class the object belongs to (<c>Classing</c>).</summary>
        public MvrReference<MvrClass>? Class { get; set; }

        /// <summary>The layer, group or object this object is in.</summary>
        public MvrNode? Parent { get; internal set; }

        /// <summary>
        /// Transform relative to the global origin: this and all parents' matrices combined. A <see cref="ParametricObject.ChildPosition"/>
        /// (attachment to a geometry of the parent's GDTF) is not taken into account.
        /// </summary>
        public MvrMatrix AbsoluteMatrix
        {
            get
            {
                var result = Matrix;
                for (var node = Parent; node != null; node = (node as MvrObject)?.Parent)
                    result *= node is MvrObject parent ? parent.Matrix : ((Layer)node).Matrix;
                return result;
            }
        }

        /// <summary>The layer the object is in, or <c>null</c> while it is not part of one.</summary>
        public Layer? Layer
        {
            get
            {
                var node = Parent;
                while (node is MvrObject parent) node = parent.Parent;
                return node as Layer;
            }
        }

        private protected MvrObject(string name, Guid? uuid) : base(name, uuid)
        {
        }
    }

    /// <summary>A logical group of objects with its own coordinate system.</summary>
    public sealed class GroupObject : MvrObject, IMvrObjectContainer
    {
        public MvrObjectCollection Children { get; }

        public GroupObject(string name = "", Guid? uuid = null) : base(name, uuid)
        {
            Children = new MvrObjectCollection(this);
        }
    }

    /// <summary>A point fixtures can be focused on, see <see cref="Fixture.Focus"/>.</summary>
    public sealed class FocusPoint : MvrObject
    {
        public IList<SceneGeometry> Geometries { get; } = new List<SceneGeometry>();

        public FocusPoint(string name = "", Guid? uuid = null) : base(name, uuid)
        {
        }
    }

    /// <summary>The kind of object a <see cref="ParametricObject.CustomId"/> identifies.</summary>
    public enum CustomIdType
    {
        Undefined = 0,
        Fixture = 1,
        Channel = 2,
        Houselights = 4,
        NonDim = 5,
        Media = 6,
        Fog = 7,
        Effect = 8,
        Pyro = 9,
        Marker = 10
    }

    /// <summary>
    /// An object that can be linked to a GDTF fixture type, patched and selected: fixtures, trusses, supports,
    /// video screens, projectors and generic scene objects.
    /// </summary>
    public abstract class ParametricObject : MvrObject, IMvrObjectContainer
    {
        /// <summary>
        /// The parent when this object is a multipatch copy. Such an object has no own <see cref="FixtureId"/> and
        /// <see cref="CustomId"/>; those of the parent apply.
        /// </summary>
        public MvrReference<MvrObject>? Multipatch { get; set; }

        /// <summary>File name of the GDTF in the archive, e.g. <c>Robe Lighting@Robin Spiider.gdtf</c>.</summary>
        public string? GdtfSpec { get; set; }

        /// <summary>Name of the DMX mode in the GDTF.</summary>
        public string? GdtfMode { get; set; }

        public bool? CastShadow { get; set; }

        /// <summary>DMX start addresses, one per DMX break.</summary>
        public IList<Address> Addresses { get; } = new List<Address>();

        /// <summary>IP configuration per network interface.</summary>
        public IList<Network> Networks { get; } = new List<Network>();

        /// <summary>Alignments of beams.</summary>
        public IList<Alignment> Alignments { get; } = new List<Alignment>();

        /// <summary>Commands for static properties, e.g. <c>Body_Pan,f 50</c>.</summary>
        public IList<string> CustomCommands { get; } = new List<string>();

        /// <summary>Gobos, filters and emitters replaced by ones of <c>Universal.gdtt</c>.</summary>
        public IList<Overwrite> Overwrites { get; } = new List<Overwrite>();

        /// <summary>Electrical and data connections to other objects.</summary>
        public IList<Connection> Connections { get; } = new List<Connection>();

        /// <summary>Identifier for selecting the object when programming. Empty when it has none.</summary>
        public string FixtureId { get; set; } = string.Empty;

        /// <summary>
        /// Numeric fixture ID, new in MVR 1.6. When it is <c>null</c>, the writer uses <see cref="FixtureId"/> if that is a number.
        /// </summary>
        public int? FixtureIdNumeric { get; set; }

        /// <summary>Number of the object on its position.</summary>
        public int? UnitNumber { get; set; }

        /// <summary>Identifier within the <see cref="CustomIdType"/>.</summary>
        public int? CustomId { get; set; }

        public CustomIdType? CustomIdType { get; set; }

        /// <summary>Legacy value of MVR 1.5 files, kept when it was read.</summary>
        public int? FixtureTypeId { get; set; }

        /// <summary>
        /// Path of the geometry in the parent's GDTF this object is attached to, e.g. <c>Base.Yoke.Head</c>.
        /// Only fixtures and trusses have it.
        /// </summary>
        public string? ChildPosition { get; set; }

        /// <summary>Objects attached to this one.</summary>
        public MvrObjectCollection Children { get; }

        private protected ParametricObject(string name, Guid? uuid) : base(name, uuid)
        {
            Children = new MvrObjectCollection(this);
        }

        /// <summary>The object's own geometry; <c>null</c> for fixtures, whose geometry is in the GDTF.</summary>
        internal virtual IList<SceneGeometry>? OwnGeometries => null;
    }

    /// <summary>A lighting fixture. Its geometry and channels are defined in the GDTF.</summary>
    public sealed class Fixture : ParametricObject
    {
        /// <summary>The focus point the fixture aims at.</summary>
        public MvrReference<FocusPoint>? Focus { get; set; }

        /// <summary>The position the fixture hangs on.</summary>
        public MvrReference<Position>? Position { get; set; }

        /// <summary>True when all pan channels are inverted.</summary>
        public bool DmxInvertPan { get; set; }

        /// <summary>True when all tilt channels are inverted.</summary>
        public bool DmxInvertTilt { get; set; }

        /// <summary>The purpose of the fixture.</summary>
        public string? Function { get; set; }

        /// <summary>Network protocols and the interfaces they use.</summary>
        public IList<Protocol> Protocols { get; } = new List<Protocol>();

        /// <summary>Color assigned to the fixture, e.g. of a color filter.</summary>
        public ColorCIE? Color { get; set; }

        /// <summary>Parts of <see cref="MappingDefinition"/>s shown by the fixture.</summary>
        public IList<Mapping> Mappings { get; } = new List<Mapping>();

        public Gobo? Gobo { get; set; }

        public Fixture(string name = "", Guid? uuid = null) : base(name, uuid)
        {
        }
    }

    /// <summary>A generic object, such as stage decks or set pieces.</summary>
    public sealed class SceneObject : ParametricObject
    {
        public IList<SceneGeometry> Geometries { get; } = new List<SceneGeometry>();
        internal override IList<SceneGeometry> OwnGeometries => Geometries;

        public SceneObject(string name = "", Guid? uuid = null) : base(name, uuid)
        {
        }
    }

    public sealed class Truss : ParametricObject
    {
        public IList<SceneGeometry> Geometries { get; } = new List<SceneGeometry>();
        internal override IList<SceneGeometry> OwnGeometries => Geometries;

        /// <summary>The position the truss belongs to.</summary>
        public MvrReference<Position>? Position { get; set; }

        public string? Function { get; set; }

        public Truss(string name = "", Guid? uuid = null) : base(name, uuid)
        {
        }
    }

    /// <summary>A support, such as a chain hoist.</summary>
    public sealed class Support : ParametricObject
    {
        public IList<SceneGeometry> Geometries { get; } = new List<SceneGeometry>();
        internal override IList<SceneGeometry> OwnGeometries => Geometries;

        /// <summary>The position the support belongs to.</summary>
        public MvrReference<Position>? Position { get; set; }

        public string? Function { get; set; }

        /// <summary>Chain length applied to the GDTF.</summary>
        public double ChainLength { get; set; }

        public Support(string name = "", Guid? uuid = null) : base(name, uuid)
        {
        }
    }

    public sealed class VideoScreen : ParametricObject
    {
        public IList<SceneGeometry> Geometries { get; } = new List<SceneGeometry>();
        internal override IList<SceneGeometry> OwnGeometries => Geometries;

        /// <summary>Video inputs of the screen.</summary>
        public IList<MediaSource> Sources { get; } = new List<MediaSource>();

        public string? Function { get; set; }

        public VideoScreen(string name = "", Guid? uuid = null) : base(name, uuid)
        {
        }
    }

    public sealed class Projector : ParametricObject
    {
        public IList<SceneGeometry> Geometries { get; } = new List<SceneGeometry>();
        internal override IList<SceneGeometry> OwnGeometries => Geometries;

        /// <summary>What the projector shows.</summary>
        public IList<Projection> Projections { get; } = new List<Projection>();

        public Projector(string name = "", Guid? uuid = null) : base(name, uuid)
        {
        }
    }
}
