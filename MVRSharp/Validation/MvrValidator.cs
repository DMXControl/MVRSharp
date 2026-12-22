using System;
using System.Collections.Generic;
using System.Linq;
using GDTFSharp.Serialization;
using MVRSharp.Models;
using MVRSharp.Serialization;
using MVRSharp.Types;

namespace MVRSharp.Validation
{
    /// <summary>The problems <see cref="MvrValidator"/> found.</summary>
    public sealed class MvrValidationResult
    {
        public IReadOnlyList<MvrDiagnostic> Diagnostics { get; }
        public IEnumerable<MvrDiagnostic> Errors => Diagnostics.Where(d => d.Severity == MvrDiagnosticSeverity.Error);
        public IEnumerable<MvrDiagnostic> Warnings => Diagnostics.Where(d => d.Severity == MvrDiagnosticSeverity.Warning);

        /// <summary>True when there are no errors.</summary>
        public bool IsValid => !Errors.Any();

        public MvrValidationResult(IReadOnlyList<MvrDiagnostic> diagnostics)
        {
            Diagnostics = diagnostics;
        }

        public override string ToString() => string.Join(Environment.NewLine, Diagnostics);
    }

    /// <summary>
    /// Checks a scene against the MVR spec, however it was made. Errors violate the spec, warnings are most likely mistakes.
    /// </summary>
    public static class MvrValidator
    {
        /// <summary>Checks the scene description only, without the files of an archive.</summary>
        public static MvrValidationResult Validate(MvrDocument document)
        {
            var run = new Run(document);
            run.ValidateDocument();
            return new MvrValidationResult(run.Diagnostics);
        }

        /// <summary>Checks the scene description, the files it refers to and the DMX patch.</summary>
        public static MvrValidationResult Validate(MvrArchive archive)
        {
            var run = new Run(archive.Document);
            run.ValidateDocument();
            run.ValidateFiles(archive);
            return new MvrValidationResult(run.Diagnostics);
        }

        private sealed class Run
        {
            private readonly MvrDocument _document;
            private readonly List<MvrObject> _objects;
            private readonly HashSet<MvrNode> _nodes = new HashSet<MvrNode>();

            public readonly List<MvrDiagnostic> Diagnostics = new List<MvrDiagnostic>();

            public Run(MvrDocument document)
            {
                _document = document;
                _objects = document.Scene.AllObjects().ToList();
            }

            private void Error(string message, object? location = null) =>
                Diagnostics.Add(new MvrDiagnostic(MvrDiagnosticSeverity.Error, message, location?.ToString()));

            private void Warn(string message, object? location = null) =>
                Diagnostics.Add(new MvrDiagnostic(MvrDiagnosticSeverity.Warning, message, location?.ToString()));

            public void ValidateDocument()
            {
                var scene = _document.Scene;
                if (string.IsNullOrWhiteSpace(_document.Provider)) Warn("The provider is empty.");
                if (string.IsNullOrWhiteSpace(_document.ProviderVersion)) Warn("The provider version is empty.");

                CheckUuids(scene.Classes.Cast<MvrNode>().Concat(scene.Positions).Concat(scene.Symdefs)
                    .Concat(scene.MappingDefinitions).Concat(scene.Layers).Concat(_objects));
                CheckMatrices();

                foreach (var definition in scene.MappingDefinitions)
                {
                    if (definition.Source == null) Error("The mapping definition has no source.", definition);
                    if (definition.SizeX <= 0 || definition.SizeY <= 0) Error("The size of the mapping definition must be positive.", definition);
                }

                foreach (var symdef in scene.Symdefs)
                {
                    CheckSymbols(symdef.Geometries, symdef);
                    if (IsRecursive(symdef)) Error("The symbol definition contains itself.", symdef);
                }

                foreach (var layer in scene.Layers)
                {
                    if (!layer.Matrix.IsTranslation || layer.Matrix.O1 != 0 || layer.Matrix.O2 != 0)
                        Error("The matrix of a layer may only contain an elevation.", layer);
                }

                foreach (var item in _objects) CheckObject(item);
                CheckFixtureIds();
            }

            private void CheckUuids(IEnumerable<MvrNode> nodes)
            {
                var uuids = new Dictionary<Guid, MvrNode>();
                foreach (var node in nodes)
                {
                    if (!_nodes.Add(node)) Error("The node is in the scene more than once.", node);
                    else if (node.Uuid == Guid.Empty) Error("The UUID is empty.", node);
                    else if (!uuids.TryAdd(node.Uuid, node)) Error($"The UUID {MvrFormat.FormatUuid(node.Uuid)} is already used by {uuids[node.Uuid]}.", node);
                }
            }

            private void CheckMatrices()
            {
                void Check(MvrMatrix matrix, object location)
                {
                    if (!matrix.IsFinite()) Error("The matrix contains NaN or infinity.", location);
                    else if (matrix == default) Error("The matrix is all zeros.", location);
                }

                foreach (var layer in _document.Scene.Layers) Check(layer.Matrix, layer);
                foreach (var item in _objects) Check(item.Matrix, item);
            }

            private void CheckReference<T>(MvrReference<T>? reference, string name, object location) where T : MvrNode
            {
                if (reference != null && (reference.Target == null || !_nodes.Contains(reference.Target)))
                    Error($"{name} refers to {MvrFormat.FormatUuid(reference.Uuid)}, which is not in the scene.", location);
            }

            private void CheckSymbols(IEnumerable<SceneGeometry> geometries, MvrNode owner)
            {
                foreach (var symbol in geometries.OfType<Symbol>()) CheckReference(symbol.Symdef, "Symbol", owner);
            }

            private static bool IsRecursive(Symdef start)
            {
                var visited = new HashSet<Symdef>();
                var pending = new Stack<Symdef>();
                pending.Push(start);
                while (pending.Count > 0)
                {
                    foreach (var symbol in pending.Pop().Geometries.OfType<Symbol>())
                    {
                        if (!(symbol.Symdef.Target is { } target)) continue;
                        if (target == start) return true;
                        if (visited.Add(target)) pending.Push(target);
                    }
                }

                return false;
            }

            private void CheckObject(MvrObject item)
            {
                CheckReference(item.Class, "Classing", item);
                if (item is FocusPoint focus) CheckSymbols(focus.Geometries, item);
                if (!(item is ParametricObject source)) return;

                if (source.OwnGeometries is { } geometries) CheckSymbols(geometries, item);
                CheckReference(source.Multipatch, "Multipatch", item);
                if (source.Multipatch != null)
                {
                    if (source.Multipatch.Target == source) Error("The object is its own multipatch parent.", item);
                    if (source.FixtureId.Length > 0 || (source.CustomId ?? 0) != 0)
                        Error("An object with a multipatch parent must not have an own fixture ID or custom ID.", item);
                }

                if (source.GdtfSpec != null && source.GdtfMode == null) Error("The object has a GDTF but no DMX mode.", item);
                foreach (var group in source.Addresses.GroupBy(a => a.Break).Where(g => g.Count() > 1))
                    Error($"DMX break {group.Key} has more than one address.", item);
                if (source.Addresses.Any(a => a.DmxAddress.Absolute < 0 || a.Break < 0)) Error("DMX addresses and breaks must not be negative.", item);
                if ((source.UnitNumber ?? 0) < 0 || (source.FixtureIdNumeric ?? 0) < 0) Error("Unit number and numeric fixture ID must not be negative.", item);
                foreach (var connection in source.Connections) CheckReference(connection.ToObject, "Connection", item);

                switch (source)
                {
                    case Truss truss:
                        CheckReference(truss.Position, "Position", item);
                        break;
                    case Support support:
                        CheckReference(support.Position, "Position", item);
                        break;
                    case Fixture fixture:
                        CheckReference(fixture.Position, "Position", item);
                        CheckReference(fixture.Focus, "Focus", item);
                        foreach (var mapping in fixture.Mappings) CheckReference(mapping.Definition, "Mapping", item);
                        if (fixture.Mappings.GroupBy(m => m.Definition.Uuid).Any(g => g.Count() > 1))
                            Error("The fixture has several mappings to the same definition.", item);
                        if (fixture.Protocols.Where(p => p.Name.Length > 0).GroupBy(p => p.Name).Any(g => g.Count() > 1))
                            Error("The names of the protocols are not unique.", item);
                        break;
                }
            }

            private void CheckFixtureIds()
            {
                foreach (var group in _objects.OfType<ParametricObject>()
                             .Where(o => o.Multipatch == null && o.FixtureId.Length > 0)
                             .GroupBy(o => o.FixtureId).Where(g => g.Count() > 1))
                    Warn($"Fixture ID {group.Key} is used by {group.Count()} objects.", group.First());
            }

            // ---- Files --------------------------------------------------------------------------------------------

            public void ValidateFiles(MvrArchive archive)
            {
                foreach (var name in archive.Resources.Keys)
                {
                    if (string.Equals(name, MvrArchive.RootFileName, StringComparison.OrdinalIgnoreCase))
                        Error($"'{name}' is the name of the scene description and cannot be used for another file.");
                    else if (!MvrArchive.IsValidFileName(name)) Error($"'{name}' is not a valid file name; folders are not allowed either.");
                }

                var missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                void Require(bool exists, string name, object location)
                {
                    if (!exists && missing.Add(name)) Error($"The file '{name}' is not in the archive.", location);
                }

                void RequireModels(IEnumerable<SceneGeometry> geometries, object location)
                {
                    foreach (var geometry in geometries.OfType<Geometry3D>()) Require(archive.GetModel(geometry) != null, geometry.FileName, location);
                }

                void RequireSource(MediaSource? source, object location)
                {
                    if (source?.Type == MediaSourceType.File) Require(archive.GetResource(source.Value) != null, source.Value, location);
                }

                foreach (var symdef in _document.Scene.Symdefs) RequireModels(symdef.Geometries, symdef);
                foreach (var definition in _document.Scene.MappingDefinitions) RequireSource(definition.Source, definition);

                var broken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var ranges = new List<(DmxRange Range, ParametricObject Owner)>();
                foreach (var item in _objects)
                {
                    if (item is FocusPoint focus) RequireModels(focus.Geometries, item);
                    if (!(item is ParametricObject source)) continue;
                    if (source.OwnGeometries is { } geometries) RequireModels(geometries, item);
                    if (source is VideoScreen screen)
                        foreach (var media in screen.Sources) RequireSource(media, item);
                    if (source is Projector projector)
                        foreach (var media in projector.Projections.SelectMany(p => p.Sources)) RequireSource(media, item);
                    if (source.GdtfSpec == null || broken.Contains(source.GdtfSpec)) continue;

                    Require(archive.GetResource(source.GdtfSpec, ".gdtf") != null, source.GdtfSpec, item);
                    try
                    {
                        if (archive.GetGdtf(source) == null || source.GdtfMode == null) continue;
                        if (archive.GetDmxMode(source) == null) Error($"'{source.GdtfSpec}' has no DMX mode '{source.GdtfMode}'.", item);
                        else ranges.AddRange(archive.GetDmxRanges(source).Select(r => (r, source)));
                    }
                    catch (GdtfReadException e)
                    {
                        broken.Add(source.GdtfSpec);
                        Error($"'{source.GdtfSpec}' cannot be read: {e.Message}", item);
                    }
                }

                CheckOverlaps(ranges);
            }

            private void CheckOverlaps(List<(DmxRange Range, ParametricObject Owner)> ranges)
            {
                ranges.Sort((a, b) => a.Range.Start.Absolute.CompareTo(b.Range.Start.Absolute));
                for (var i = 1; i < ranges.Count; i++)
                {
                    // Objects of the same size at the same address are patched in parallel on purpose.
                    var (previous, current) = (ranges[i - 1], ranges[i]);
                    if (!previous.Range.Overlaps(current.Range)) continue;
                    if (previous.Range.Start == current.Range.Start && previous.Range.Count == current.Range.Count) continue;
                    Warn($"DMX addresses {current.Range} overlap with {previous.Owner} at {previous.Range}.", current.Owner);
                }
            }
        }
    }
}
