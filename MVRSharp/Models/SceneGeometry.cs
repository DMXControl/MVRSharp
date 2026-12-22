using System;
using MVRSharp.Types;

namespace MVRSharp.Models
{
    /// <summary>A visible part of an object or symbol definition: a <see cref="Geometry3D"/> or a <see cref="Symbol"/>.</summary>
    public abstract class SceneGeometry : MvrElement
    {
        /// <summary>Transform relative to the containing object.</summary>
        public MvrMatrix Matrix { get; set; } = MvrMatrix.Identity;

        private protected SceneGeometry()
        {
        }
    }

    /// <summary>Geometry from a 3D file (<c>.3ds</c>, <c>.gltf</c>, <c>.glb</c>) in the archive.</summary>
    public sealed class Geometry3D : SceneGeometry
    {
        /// <summary>File name in the archive. Without an extension, <c>.3ds</c> is assumed.</summary>
        public string FileName { get; set; }

        public Geometry3D(string fileName)
        {
            FileName = fileName ?? throw new ArgumentNullException(nameof(fileName));
        }

        public override string ToString() => $"Geometry3D[{FileName}]";
    }

    /// <summary>An instance of a <see cref="Symdef"/>.</summary>
    public sealed class Symbol : SceneGeometry
    {
        public Guid Uuid { get; set; }

        /// <summary>The definition that provides the geometry.</summary>
        public MvrReference<Symdef> Symdef { get; set; }

        public Symbol(MvrReference<Symdef> symdef, Guid? uuid = null)
        {
            Symdef = symdef ?? throw new ArgumentNullException(nameof(symdef));
            Uuid = uuid ?? Guid.NewGuid();
        }

        public override string ToString() => $"Symbol[{Symdef}]";
    }
}
