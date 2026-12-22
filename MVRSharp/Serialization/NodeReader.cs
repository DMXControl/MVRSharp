using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using MVRSharp.Models;
using MVRSharp.Types;

namespace MVRSharp.Serialization
{
    /// <summary>
    /// Typed access to one XML element. Remembers what was read; <see cref="Finish"/> hands everything else over to the
    /// model as unknown content. Values that cannot be parsed are reported and end up there as well.
    /// </summary>
    internal sealed class NodeReader
    {
        private readonly HashSet<XObject> _consumed = new HashSet<XObject>();
        private readonly HashSet<string> _containers = new HashSet<string>(StringComparer.Ordinal);

        public delegate bool Parser<T>(string? text, out T value);

        public XElement Element { get; }
        public MvrReadContext Context { get; }

        public NodeReader(XElement element, MvrReadContext context)
        {
            Element = element;
            Context = context;
        }

        // ---- Attributes -------------------------------------------------------------------------------------------

        /// <summary>The attribute's text, or <c>null</c>. Falls back to a different case, which some files use.</summary>
        public string? Attribute(string name)
        {
            var attribute = FindAttribute(name);
            if (attribute != null) _consumed.Add(attribute);
            return attribute?.Value;
        }

        private XAttribute? FindAttribute(string name) =>
            Element.Attribute(name) ?? Element.Attributes().FirstOrDefault(a => string.Equals(a.Name.LocalName, name, StringComparison.OrdinalIgnoreCase));

        public string RequiredAttribute(string name)
        {
            var value = Attribute(name);
            if (value == null) Context.Error($"Attribute '{name}' is missing.", Element);
            return value ?? string.Empty;
        }

        /// <summary>Parses an attribute; <c>null</c> when it is missing, empty or invalid (reported and kept).</summary>
        public T? Attribute<T>(string name, Parser<T> parse) where T : struct
        {
            var attribute = FindAttribute(name);
            if (attribute == null) return null;
            if (string.IsNullOrWhiteSpace(attribute.Value))
            {
                _consumed.Add(attribute);
                return null;
            }

            return Parse(attribute, attribute.Value, parse);
        }

        /// <summary>The UUID identifying the node. A missing or invalid one is replaced, since the format requires it.</summary>
        public Guid Uuid()
        {
            var uuid = Attribute<Guid>("uuid", MvrFormat.TryParseUuid);
            if (uuid != null && uuid != Guid.Empty) return uuid.Value;
            if (uuid == Guid.Empty || string.IsNullOrWhiteSpace((string?)Element.Attribute("uuid")))
                Context.Error("The UUID is missing or empty; a new one was generated.", Element);
            return Guid.NewGuid();
        }

        public MvrReference<T>? ReferenceAttribute<T>(string name) where T : MvrNode =>
            ToReference<T>(Attribute<Guid>(name, MvrFormat.TryParseUuid));

        // ---- Child elements ---------------------------------------------------------------------------------------

        public XElement? Child(string name)
        {
            var child = Element.Element(name);
            if (child != null) _consumed.Add(child);
            return child;
        }

        public void Consume(XObject source) => _consumed.Add(source);

        /// <summary>The child's text, or <c>null</c> when it is missing or empty.</summary>
        public string? Text(string name)
        {
            var text = Child(name)?.Value;
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }

        /// <summary>Parses a child; <c>null</c> when it is missing, empty or invalid (reported and kept).</summary>
        public T? Value<T>(string name, Parser<T> parse) where T : struct
        {
            var child = Element.Element(name);
            if (child == null) return null;
            if (string.IsNullOrWhiteSpace(child.Value))
            {
                _consumed.Add(child);
                return null;
            }

            return Parse(child, child.Value, parse);
        }

        public int? Int(string name) => Value<int>(name, MvrFormat.TryParseInt);

        public MvrMatrix Matrix() => Value<MvrMatrix>("Matrix", MvrMatrix.TryParse) ?? MvrMatrix.Identity;

        public MvrReference<T>? Reference<T>(string name) where T : MvrNode => ToReference<T>(Value<Guid>(name, MvrFormat.TryParseUuid));

        private MvrReference<T>? ToReference<T>(Guid? uuid) where T : MvrNode =>
            uuid == null || uuid == Guid.Empty ? null : Context.Reference<T>(uuid.Value, Element);

        private T? Parse<T>(XObject source, string text, Parser<T> parse) where T : struct
        {
            if (parse(text, out var value))
            {
                _consumed.Add(source);
                return value;
            }

            Context.Error($"'{(text.Length > 100 ? text.Substring(0, 100) + "…" : text)}' is not a valid value.", source);
            return null;
        }

        // ---- Lists ------------------------------------------------------------------------------------------------

        /// <summary>The elements named <paramref name="item"/> in the list node <paramref name="container"/>.</summary>
        public IEnumerable<XElement> Items(string container, string item) => Items(container, name => name == item);

        public IEnumerable<XElement> Items(string container, Func<string, bool> isKnown)
        {
            _containers.Add(container);
            foreach (var list in Element.Elements(container))
            foreach (var child in list.Elements().Where(e => isKnown(e.Name.LocalName)))
            {
                _consumed.Add(child);
                yield return child;
            }
        }

        public void ReadList<T>(string container, string item, ICollection<T> target, Func<XElement, T> read)
        {
            foreach (var element in Items(container, item)) target.Add(read(element));
        }

        // ---- The rest ---------------------------------------------------------------------------------------------

        public T Finish<T>(T target) where T : MvrElement
        {
            var name = Element.Name.LocalName;
            foreach (var attribute in Element.Attributes().Where(a => !_consumed.Contains(a) && !a.IsNamespaceDeclaration))
            {
                Context.Unknown($"Attribute '{attribute.Name.LocalName}' of {name} is unknown; it was kept.", attribute);
                target.UnknownAttributes.Add(new XAttribute(attribute));
            }

            foreach (var child in Element.Elements().Where(e => !_consumed.Contains(e)))
            {
                var childName = child.Name.LocalName;
                if (!_containers.Contains(childName))
                {
                    Keep(child, null, name);
                    continue;
                }

                foreach (var item in child.Elements().Where(e => !_consumed.Contains(e))) Keep(item, childName, childName);
            }

            return target;

            void Keep(XElement element, string? container, string parent)
            {
                Context.Unknown($"Element '{element.Name.LocalName}' in {parent} is unknown, repeated or invalid; it was kept.", element);
                target.UnknownContent.Add(new UnknownContent(new XElement(element), container));
            }
        }
    }
}
