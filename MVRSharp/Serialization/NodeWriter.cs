using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using MVRSharp.Models;
using MVRSharp.Types;

namespace MVRSharp.Serialization
{
    /// <summary>Builds one XML element. <see cref="Finish"/> adds unknown content and puts the children in the order of the schema.</summary>
    internal sealed class NodeWriter
    {
        private readonly HashSet<string> _written = new HashSet<string>(StringComparer.Ordinal);

        public XElement Element { get; }

        public NodeWriter(string name)
        {
            Element = new XElement(name);
        }

        public NodeWriter Attribute(string name, string? value)
        {
            if (value != null) Element.SetAttributeValue(name, value);
            return this;
        }

        public NodeWriter Node(MvrNode node)
        {
            // The name comes first because that is what readers of the XML look for.
            if (node.Name.Length > 0) Attribute("name", node.Name);
            return Attribute("uuid", MvrFormat.FormatUuid(node.Uuid));
        }

        public NodeWriter Child(string name, string? value) => value == null ? this : Child(new XElement(name, value));

        public NodeWriter Child(XElement? child)
        {
            if (child == null) return this;
            _written.Add(child.Name.LocalName);
            Element.Add(child);
            return this;
        }

        public NodeWriter Int(string name, int? value) => Child(name, value == null ? null : GDTFSharp.Types.GdtfFormat.FormatInt(value.Value));

        public NodeWriter Matrix(MvrMatrix matrix) => matrix.IsIdentity ? this : Child("Matrix", matrix.ToString());

        public NodeWriter Reference<T>(string name, MvrReference<T>? reference) where T : MvrNode =>
            Child(name, reference == null ? null : MvrFormat.FormatUuid(reference.Uuid));

        /// <summary>Adds a list node. Empty lists are left out unless the format requires the node.</summary>
        public NodeWriter List(string name, IEnumerable<XElement> items, bool always = false)
        {
            var list = new XElement(name, items);
            return list.HasElements || always ? Child(list) : this;
        }

        public XElement Finish(MvrElement source, string[]? order = null, params (string Name, string Value)[] mandatory)
        {
            foreach (var attribute in source.UnknownAttributes)
            {
                if (Element.Attribute(attribute.Name) == null) Element.Add(new XAttribute(attribute));
            }

            foreach (var unknown in source.UnknownContent)
            {
                if (unknown.Container == null)
                {
                    // A value that could not be read, or a repeated one, must not compete with the one from the model.
                    if (!_written.Contains(unknown.Element.Name.LocalName)) Element.Add(new XElement(unknown.Element));
                    continue;
                }

                var container = Element.Element(unknown.Container);
                if (container == null) Element.Add(container = new XElement(unknown.Container));
                container.Add(new XElement(unknown.Element));
            }

            foreach (var (name, value) in mandatory)
            {
                if (Element.Element(name) == null) Element.Add(new XElement(name, value));
            }

            if (order != null)
            {
                var children = Element.Elements().OrderBy(e =>
                {
                    var index = Array.IndexOf(order, e.Name.LocalName);
                    return index < 0 ? int.MaxValue : index;
                }).ToList();
                foreach (var child in children) child.Remove();
                Element.Add(children);
            }

            return Element;
        }
    }
}
