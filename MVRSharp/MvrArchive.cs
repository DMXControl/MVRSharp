using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.CompilerServices;
using GDTFSharp;
using GDTFSharp.Models;
using GDTFSharp.Serialization;
using MVRSharp.Models;
using MVRSharp.Serialization;
using MVRSharp.Validation;

namespace MVRSharp
{
    /// <summary>
    /// A <c>.mvr</c> file: a zip archive with <c>GeneralSceneDescription.xml</c> plus the files it refers to (GDTF fixture
    /// types, 3D models, textures, media), all in the archive root. The files are loaded into memory.
    /// </summary>
    public sealed class MvrArchive
    {
        /// <summary>Name of the scene description in the archive root.</summary>
        public const string RootFileName = "GeneralSceneDescription.xml";

        /// <summary>Name of the GDTF template that <see cref="Overwrite"/>s refer to.</summary>
        public const string UniversalTemplateName = "Universal.gdtt";

        // Keyed by the file content itself, so replacing a resource automatically loads the new fixture type.
        private readonly ConditionalWeakTable<byte[], GdtfArchiveReadResult> _gdtfCache = new ConditionalWeakTable<byte[], GdtfArchiveReadResult>();

        /// <summary>The scene description.</summary>
        public MvrDocument Document { get; set; }

        /// <summary>
        /// Every file except the scene description, keyed by its name. Names must not differ only by case, so lookups ignore
        /// it. Files are written back unchanged; for GDTFs of unmodified fixture types the format demands that.
        /// </summary>
        public IDictionary<string, byte[]> Resources { get; } = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);

        public MvrArchive(MvrDocument document)
        {
            Document = document ?? throw new ArgumentNullException(nameof(document));
        }

        // ---- Reading ----------------------------------------------------------------------------------------------

        /// <summary>Imports a <c>.mvr</c> file. Problems are collected in the result unless <see cref="MvrReadOptions.Strict"/> is set.</summary>
        public static MvrArchiveReadResult Load(string path, MvrReadOptions? options = null)
        {
            using var stream = File.OpenRead(path);
            return Load(stream, options);
        }

        public static MvrArchiveReadResult Load(Stream stream, MvrReadOptions? options = null)
        {
            try
            {
                using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
                return Load(zip, options);
            }
            catch (InvalidDataException e)
            {
                throw new MvrReadException($"The file is not a valid zip archive: {e.Message}", e);
            }
        }

        private static MvrArchiveReadResult Load(ZipArchive zip, MvrReadOptions? options)
        {
            var entries = zip.Entries.Where(e => !e.FullName.EndsWith("/", StringComparison.Ordinal) && !e.FullName.EndsWith("\\", StringComparison.Ordinal)).ToList();
            var root = entries.FirstOrDefault(e => string.Equals(NormalizePath(e.FullName), RootFileName, StringComparison.OrdinalIgnoreCase));
            if (root == null) throw new MvrReadException($"The archive has no {RootFileName}.");

            MvrReadResult description;
            using (var stream = root.Open()) description = MvrReader.Read(stream, options);

            var diagnostics = description.Diagnostics.ToList();
            var archive = new MvrArchive(description.Document);
            foreach (var entry in entries.Where(e => e != root))
            {
                var name = NormalizePath(entry.FullName);
                if (archive.Resources.ContainsKey(name))
                {
                    var diagnostic = new MvrDiagnostic(MvrDiagnosticSeverity.Error, $"The archive contains '{entry.FullName}' more than once; only the first file was kept.");
                    if (options?.Strict == true) throw new MvrReadException(diagnostic);
                    diagnostics.Add(diagnostic);
                    continue;
                }

                using var stream = entry.Open();
                using var buffer = new MemoryStream();
                stream.CopyTo(buffer);
                archive.Resources[name] = buffer.ToArray();
            }

            return new MvrArchiveReadResult(archive, diagnostics);
        }

        // ---- Writing ----------------------------------------------------------------------------------------------

        /// <summary>
        /// Exports a <c>.mvr</c> file, overwriting an existing one. The file is written next to the target first, so a failed
        /// export does not damage an existing file.
        /// </summary>
        public void Save(string path)
        {
            var target = Path.GetFullPath(path);
            var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = File.Create(temporary)) Save(stream);
                if (File.Exists(target)) File.Replace(temporary, target, null);
                else File.Move(temporary, target);
            }
            finally
            {
                File.Delete(temporary); // does nothing after a successful export
            }
        }

        /// <summary>Writes the scene description first, then the files sorted by name.</summary>
        public void Save(Stream stream)
        {
            using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
            using (var root = zip.CreateEntry(RootFileName, CompressionLevel.Optimal).Open()) MvrWriter.Write(Document, root);

            foreach (var resource in Resources.OrderBy(r => r.Key, StringComparer.Ordinal))
            {
                using var entry = zip.CreateEntry(resource.Key, GetCompression(resource.Key)).Open();
                entry.Write(resource.Value, 0, resource.Value.Length);
            }
        }

        /// <summary>The archive as the bytes of a <c>.mvr</c> file.</summary>
        public byte[] ToArray()
        {
            using var stream = new MemoryStream();
            Save(stream);
            return stream.ToArray();
        }

        private static CompressionLevel GetCompression(string name)
        {
            switch (Path.GetExtension(name).ToLowerInvariant())
            {
                case ".gdtf": // these are compressed already
                case ".gdtt":
                case ".png":
                case ".jpg":
                case ".jpeg":
                    return CompressionLevel.NoCompression;
                default:
                    return CompressionLevel.Optimal;
            }
        }

        // ---- Files ------------------------------------------------------------------------------------------------

        /// <summary>
        /// Finds a file by the name the scene uses for it. When there is no such file and <paramref name="defaultExtension"/>
        /// is given, the name with that extension is tried.
        /// </summary>
        public byte[]? GetResource(string name, string? defaultExtension = null)
        {
            var trimmed = name.Trim();
            if (Resources.TryGetValue(trimmed, out var content)) return content;
            return defaultExtension != null && Resources.TryGetValue(trimmed + defaultExtension, out content) ? content : null;
        }

        /// <summary>The 3D file of a geometry, or <c>null</c> when it is not in the archive.</summary>
        public byte[]? GetModel(Geometry3D geometry) => GetResource(geometry.FileName, ".3ds");

        // ---- GDTF -------------------------------------------------------------------------------------------------

        /// <summary>
        /// Loads a GDTF of the archive by its <see cref="ParametricObject.GdtfSpec"/>. The result is cached, so fixtures of the
        /// same type share it. Changes to it are only exported after <see cref="AddGdtf"/>.
        /// </summary>
        /// <returns><c>null</c> when the archive does not contain the file.</returns>
        /// <exception cref="GdtfReadException">The file is not a readable GDTF.</exception>
        public GdtfArchiveReadResult? GetGdtf(string? gdtfSpec)
        {
            var content = gdtfSpec == null ? null : GetResource(gdtfSpec, ".gdtf");
            return content == null ? null : LoadGdtf(content);
        }

        /// <summary>Loads the GDTF of an object, see <see cref="GetGdtf(string)"/>.</summary>
        public GdtfArchiveReadResult? GetGdtf(ParametricObject source) => GetGdtf(source.GdtfSpec);

        /// <summary>Loads the template <see cref="UniversalTemplateName"/>, if the archive has one.</summary>
        public GdtfArchiveReadResult? GetUniversalTemplate() =>
            GetResource(UniversalTemplateName) is { } content ? LoadGdtf(content) : null;

        private GdtfArchiveReadResult LoadGdtf(byte[] content) => _gdtfCache.GetValue(content, c =>
        {
            using var stream = new MemoryStream(c, writable: false);
            return GdtfArchive.Load(stream);
        });

        /// <summary>The DMX mode an object uses, or <c>null</c> when the GDTF is missing or has no such mode.</summary>
        /// <exception cref="GdtfReadException">The GDTF is not readable.</exception>
        public DmxMode? GetDmxMode(ParametricObject source)
        {
            if (source.GdtfMode == null) return null;
            var modes = GetGdtf(source)?.Archive.Document.FixtureType.DmxModes;
            return modes?.FirstOrDefault(m => m.Name.Value == source.GdtfMode) ??
                   modes?.FirstOrDefault(m => m.Name.Value.Trim() == source.GdtfMode.Trim());
        }

        /// <summary>
        /// The DMX addresses an object occupies according to its GDTF: one range per patched break. Empty when the object is
        /// not patched or its DMX mode is not available.
        /// </summary>
        /// <exception cref="GdtfReadException">The GDTF is not readable.</exception>
        public IReadOnlyList<DmxRange> GetDmxRanges(ParametricObject source)
        {
            if (!source.Addresses.Any(a => a.IsPatched) || !(GetDmxMode(source) is { } mode)) return Array.Empty<DmxRange>();
            var footprint = mode.GetFootprint();
            return source.Addresses
                .Where(a => a.IsPatched && footprint.ContainsKey(a.Break + 1) && footprint[a.Break + 1] > 0)
                .Select(a => new DmxRange(a.Break, a.DmxAddress, footprint[a.Break + 1]))
                .ToList();
        }

        /// <summary>
        /// Puts a fixture type into the archive and returns the name to use as <see cref="ParametricObject.GdtfSpec"/>.
        /// A file of that name is replaced. To add an unmodified <c>.gdtf</c> file, copy its bytes to <see cref="Resources"/> instead.
        /// </summary>
        /// <param name="gdtf">The fixture type.</param>
        /// <param name="fileName">File name; <c>Manufacturer@Name.gdtf</c> when omitted.</param>
        public string AddGdtf(GdtfArchive gdtf, string? fileName = null)
        {
            if (gdtf == null) throw new ArgumentNullException(nameof(gdtf));
            var fixtureType = gdtf.Document.FixtureType;
            var name = fileName ?? SanitizeFileName($"{fixtureType.Manufacturer}@{fixtureType.Name.Value}") + ".gdtf";
            using var stream = new MemoryStream();
            gdtf.Save(stream);
            Resources[name] = stream.ToArray();
            return name;
        }

        // ---- Validation -------------------------------------------------------------------------------------------

        /// <summary>Checks the scene, the files it refers to and the DMX patch. See <see cref="MvrValidator"/>.</summary>
        public MvrValidationResult Validate() => MvrValidator.Validate(this);

        internal static bool IsValidFileName(string name) =>
            name.Trim().Length > 0 && name.All(c => c >= ' ' && "\\/:*?\"<>|".IndexOf(c) < 0);

        private static string SanitizeFileName(string name) =>
            string.Concat(name.Select(c => c < ' ' || "\\/:*?\"<>|".IndexOf(c) >= 0 ? '_' : c)).Trim();

        private static string NormalizePath(string path)
        {
            var normalized = path.Replace('\\', '/');
            while (normalized.StartsWith("./", StringComparison.Ordinal)) normalized = normalized.Substring(2);
            return normalized.TrimStart('/');
        }
    }

    /// <summary>The result of loading a <c>.mvr</c> file.</summary>
    public sealed class MvrArchiveReadResult
    {
        public MvrArchive Archive { get; }

        /// <summary>Problems found while reading.</summary>
        public IReadOnlyList<MvrDiagnostic> Diagnostics { get; }

        public bool HasErrors => Diagnostics.Any(d => d.Severity == MvrDiagnosticSeverity.Error);

        public MvrArchiveReadResult(MvrArchive archive, IReadOnlyList<MvrDiagnostic> diagnostics)
        {
            Archive = archive;
            Diagnostics = diagnostics;
        }
    }
}
