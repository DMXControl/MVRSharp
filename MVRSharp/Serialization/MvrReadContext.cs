using System;
using System.Collections.Generic;
using System.Xml;
using System.Xml.Linq;
using MVRSharp.Models;

namespace MVRSharp.Serialization
{
    /// <summary>State of one read: diagnostics, and references that are resolved once all nodes are known.</summary>
    internal sealed class MvrReadContext
    {
        private readonly MvrReadOptions _options;
        private readonly List<MvrDiagnostic> _diagnostics = new List<MvrDiagnostic>();
        private readonly List<Action> _resolvers = new List<Action>();
        private readonly Dictionary<Guid, MvrNode> _nodes = new Dictionary<Guid, MvrNode>();
        private readonly Dictionary<string, (string Message, XObject Source, int Count)> _unknown =
            new Dictionary<string, (string, XObject, int)>();

        public IReadOnlyList<MvrDiagnostic> Diagnostics => _diagnostics;

        public MvrReadContext(MvrReadOptions? options)
        {
            _options = options ?? new MvrReadOptions();
        }

        public void Error(string message, XObject? source) => Report(MvrDiagnosticSeverity.Error, message, source);
        public void Warning(string message, XObject? source) => Report(MvrDiagnosticSeverity.Warning, message, source);

        private void Report(MvrDiagnosticSeverity severity, string message, XObject? source)
        {
            var line = source is IXmlLineInfo info && info.HasLineInfo() ? info.LineNumber : (int?)null;
            var diagnostic = new MvrDiagnostic(severity, message, source == null ? null : Locate(source), line);
            if (severity == MvrDiagnosticSeverity.Error && _options.Strict) throw new MvrReadException(diagnostic);
            _diagnostics.Add(diagnostic);
        }

        /// <summary>Unknown content is reported once per kind, because it usually repeats for every object of the scene.</summary>
        public void Unknown(string message, XObject source)
        {
            _unknown.TryGetValue(message, out var entry);
            _unknown[message] = (message, entry.Source ?? source, entry.Count + 1);
        }

        public void Register(MvrNode node, XElement source)
        {
            if (_nodes.TryAdd(node.Uuid, node)) return;
            Warning($"UUID {node.Uuid.ToString("D").ToUpperInvariant()} is used more than once; links go to the first object.", source);
        }

        public MvrReference<T> Reference<T>(Guid uuid, XObject source) where T : MvrNode
        {
            var reference = new MvrReference<T>(uuid);
            _resolvers.Add(() =>
            {
                if (_nodes.TryGetValue(uuid, out var node) && node is T target) reference.Target = target;
                else Warning($"There is no {typeof(T).Name.Replace("Mvr", "")} with UUID {uuid.ToString("D").ToUpperInvariant()}.", source);
            });
            return reference;
        }

        public void Complete()
        {
            foreach (var resolve in _resolvers) resolve();
            foreach (var (message, source, count) in _unknown.Values)
                Report(MvrDiagnosticSeverity.Info, count == 1 ? message : $"{message} Found {count} times, first", source);
        }

        private static string Locate(XObject source)
        {
            var element = source as XElement ?? source.Parent;
            var suffix = source is XAttribute attribute ? "@" + attribute.Name.LocalName : "";
            var path = new List<string>();
            for (; element != null; element = element.Parent)
            {
                var identifier = (string?)element.Attribute("name");
                if (string.IsNullOrEmpty(identifier)) identifier = (string?)element.Attribute("uuid");
                path.Insert(0, string.IsNullOrEmpty(identifier) ? element.Name.LocalName : $"{element.Name.LocalName}[{identifier}]");
                if (!string.IsNullOrEmpty(identifier)) break; // enough to find it; full paths get very long in nested groups
            }

            return string.Join("/", path) + suffix;
        }
    }
}
