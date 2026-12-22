using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using MVRSharp.Types;

namespace MVRSharp.Models
{
    /// <summary>The content of <c>GeneralSceneDescription.xml</c>, the root file of an MVR archive.</summary>
    public sealed class MvrDocument : MvrElement
    {
        /// <summary>The MVR version this library writes.</summary>
        public static readonly Version CurrentVersion = new Version(1, 6);

        /// <summary>Version of the file that was read. The writer always writes <see cref="CurrentVersion"/>.</summary>
        public Version Version { get; set; } = CurrentVersion;

        /// <summary>
        /// Name of the application that generated the file. An application that exports a file it has read before should
        /// set this and <see cref="ProviderVersion"/> to itself.
        /// </summary>
        public string Provider { get; set; }

        /// <summary>Version of the application that generated the file.</summary>
        public string ProviderVersion { get; set; }

        /// <summary>Application-specific data blocks.</summary>
        public IList<UserData> UserData { get; } = new List<UserData>();

        public Scene Scene { get; } = new Scene();

        public MvrDocument(string provider, string providerVersion)
        {
            Provider = provider ?? throw new ArgumentNullException(nameof(provider));
            ProviderVersion = providerVersion ?? throw new ArgumentNullException(nameof(providerVersion));
        }
    }

    /// <summary>A <c>Data</c> block of an application in the <c>UserData</c> node.</summary>
    public sealed class UserData : MvrElement
    {
        /// <summary>Name of the application the data belongs to.</summary>
        public string Provider { get; set; }

        /// <summary>Version of the data.</summary>
        public string Version { get; set; }

        /// <summary>The content of the block, defined by the provider: elements and text.</summary>
        public IList<XNode> Content { get; } = new List<XNode>();

        public UserData(string provider, string version = "1")
        {
            Provider = provider ?? throw new ArgumentNullException(nameof(provider));
            Version = version ?? throw new ArgumentNullException(nameof(version));
        }
    }

    /// <summary>The scene: its layers with all objects, plus the auxiliary data (<c>AUXData</c>) objects refer to.</summary>
    public sealed class Scene : MvrElement
    {
        /// <summary>Classes: groupings across layers, mostly for visibility.</summary>
        public IList<MvrClass> Classes { get; } = new List<MvrClass>();

        /// <summary>Geometry definitions that are instanced by <see cref="Symbol"/>s.</summary>
        public IList<Symdef> Symdefs { get; } = new List<Symdef>();

        /// <summary>Hanging positions: logical groups of lighting devices.</summary>
        public IList<Position> Positions { get; } = new List<Position>();

        /// <summary>Video sources for pixel mapping.</summary>
        public IList<MappingDefinition> MappingDefinitions { get; } = new List<MappingDefinition>();

        public IList<Layer> Layers { get; } = new List<Layer>();

        /// <summary>Every object of every layer, parents before their children.</summary>
        public IEnumerable<MvrObject> AllObjects() => Layers.SelectMany(l => l.Children.Descendants());

        /// <summary>Every fixture of the scene, however deeply nested.</summary>
        public IEnumerable<Fixture> AllFixtures() => AllObjects().OfType<Fixture>();

        /// <summary>Finds a scene object by its UUID.</summary>
        public MvrObject? FindObject(Guid uuid) => AllObjects().FirstOrDefault(o => o.Uuid == uuid);
    }

    /// <summary>MVR <c>Class</c>: groups objects across layers.</summary>
    public sealed class MvrClass : MvrNode
    {
        public MvrClass(string name = "", Guid? uuid = null) : base(name, uuid)
        {
        }
    }

    /// <summary>A hanging position such as a truss or a floor area.</summary>
    public sealed class Position : MvrNode
    {
        public Position(string name = "", Guid? uuid = null) : base(name, uuid)
        {
        }
    }

    /// <summary>A geometry that is defined once and instanced by <see cref="Symbol"/>s.</summary>
    public sealed class Symdef : MvrNode
    {
        /// <summary>The geometry, in the local coordinate system of the definition.</summary>
        public IList<SceneGeometry> Geometries { get; } = new List<SceneGeometry>();

        public Symdef(string name = "", Guid? uuid = null) : base(name, uuid)
        {
        }
    }

    /// <summary>An input source for color mapping across fixtures.</summary>
    public sealed class MappingDefinition : MvrNode
    {
        /// <summary>Width of the source in pixels.</summary>
        public int SizeX { get; set; }

        /// <summary>Height of the source in pixels.</summary>
        public int SizeY { get; set; }

        public MediaSource? Source { get; set; }

        /// <summary>How the source is scaled when its resolution differs.</summary>
        public ScaleHandling ScaleHandling { get; set; }

        public MappingDefinition(string name = "", Guid? uuid = null) : base(name, uuid)
        {
        }
    }

    /// <summary>A layer: the top level of the object tree.</summary>
    public sealed class Layer : MvrNode, IMvrObjectContainer
    {
        /// <summary>Transform of the layer. Only a vertical offset (elevation) is allowed.</summary>
        public MvrMatrix Matrix { get; set; } = MvrMatrix.Identity;

        public MvrObjectCollection Children { get; }

        public Layer(string name = "", Guid? uuid = null) : base(name, uuid)
        {
            Children = new MvrObjectCollection(this);
        }
    }
}
