using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Xml.Linq;

namespace MVRSharp.Models
{
    /// <summary>Base of everything in the scene description. Keeps content the library does not know, so that it is written back.</summary>
    public abstract class MvrElement
    {
        /// <summary>XML attributes that are not part of MVR 1.6.</summary>
        public IList<XAttribute> UnknownAttributes { get; } = new List<XAttribute>();

        /// <summary>Child elements that are not part of MVR 1.6, or whose value could not be read.</summary>
        public IList<UnknownContent> UnknownContent { get; } = new List<UnknownContent>();
    }

    /// <summary>An XML element the library keeps without understanding it.</summary>
    public sealed class UnknownContent
    {
        /// <summary>Name of the list node the element is in, e.g. <c>Addresses</c>; <c>null</c> when it is a direct child.</summary>
        public string? Container { get; }

        public XElement Element { get; }

        public UnknownContent(XElement element, string? container = null)
        {
            Element = element ?? throw new ArgumentNullException(nameof(element));
            Container = container;
        }

        public override string ToString() => Container == null ? $"<{Element.Name}>" : $"<{Container}><{Element.Name}>";
    }

    /// <summary>An element with a UUID and a name.</summary>
    public abstract class MvrNode : MvrElement
    {
        /// <summary>
        /// Persistent identifier, used to track the object between applications and to link objects.
        /// Keep it when the object is modified.
        /// </summary>
        public Guid Uuid { get; set; }

        public string Name { get; set; }

        private protected MvrNode(string name, Guid? uuid)
        {
            Name = name ?? throw new ArgumentNullException(nameof(name));
            Uuid = uuid ?? Guid.NewGuid();
        }

        public override string ToString() => $"{GetType().Name}[{(Name.Length > 0 ? Name : Uuid.ToString("D").ToUpperInvariant())}]";
    }

    /// <summary>
    /// A link to another node by UUID. Assign the target object directly (<c>fixture.Class = myClass</c>). A link whose target
    /// is not in the file keeps its UUID and has no <see cref="Target"/>.
    /// </summary>
    public sealed class MvrReference<T> where T : MvrNode
    {
        private readonly Guid _uuid;

        /// <summary>The linked object, or <c>null</c> when the file does not contain it.</summary>
        public T? Target { get; internal set; }

        /// <summary>UUID of the linked object.</summary>
        public Guid Uuid => Target?.Uuid ?? _uuid;

        public MvrReference(T target)
        {
            Target = target ?? throw new ArgumentNullException(nameof(target));
        }

        public MvrReference(Guid uuid)
        {
            _uuid = uuid;
        }

        [return: NotNullIfNotNull("target")]
        public static implicit operator MvrReference<T>?(T? target) => target == null ? null : new MvrReference<T>(target);

        public override string ToString() => Target?.ToString() ?? Uuid.ToString("D").ToUpperInvariant();
    }
}
