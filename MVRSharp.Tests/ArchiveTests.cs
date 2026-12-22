using System.IO.Compression;
using System.Globalization;
using System.Xml.Linq;
using GDTFSharp.Types;
using MVRSharp.Models;
using MVRSharp.Serialization;
using MVRSharp.Types;

namespace MVRSharp.Tests;

public class ArchiveTests
{
    [Fact]
    public void GdtfAndPatch()
    {
        var archive = TestScene.SaveAndLoad(TestScene.CreateSimple());
        var fixture = archive.Document.Scene.AllFixtures().Single();
        Assert.Equal("Generic", archive.GetGdtf(fixture)!.Archive.Document.FixtureType.Manufacturer);
        Assert.Same(archive.GetGdtf(fixture), archive.GetGdtf("generic@par")); // cached, extension optional
        Assert.Equal("4 channel", archive.GetDmxMode(fixture)!.Name.Value);
        var range = Assert.Single(archive.GetDmxRanges(fixture));
        Assert.Equal((522, 525, 4), (range.Start.Absolute, range.End.Absolute, range.Count));
        Assert.True(archive.Validate().IsValid);
    }

    [Fact]
    public void ValidScenesHaveNoFindings()
    {
        Assert.Empty(TestScene.CreateSimple().Validate().Diagnostics);
        // The attachment of the full scene has no GDTF on purpose; that is allowed.
        Assert.Empty(TestScene.CreateFull().Validate().Diagnostics);
    }

    [Fact]
    public void ValidatorFindsMistakes()
    {
        var archive = TestScene.CreateSimple();
        var layer = archive.Document.Scene.Layers[0];
        var first = (Fixture)layer.Children[0];
        layer.Matrix = MvrMatrix.CreateTranslation(1, 0, 0);
        layer.Children.Add(new Fixture("Overlap") { GdtfSpec = first.GdtfSpec, GdtfMode = first.GdtfMode, FixtureId = "101", Addresses = { new Address(new DmxAddress(524)) } });
        layer.Children.Add(new Fixture("Parallel") { GdtfSpec = first.GdtfSpec, GdtfMode = first.GdtfMode, Addresses = { new Address(new DmxAddress(522)) } });
        layer.Children.Add(new Fixture("Mode") { GdtfSpec = first.GdtfSpec, GdtfMode = "none" });
        layer.Children.Add(new Fixture("Missing") { GdtfSpec = "missing.gdtf", GdtfMode = "x", Class = new MvrClass() });
        layer.Children.Add(new Fixture("Twin", first.Uuid));
        layer.Children.Add(new Fixture("Multi") { Multipatch = first, FixtureId = "5" });
        layer.Children.Add(new Fixture("Broken") { GdtfSpec = "broken.gdtf", GdtfMode = "x" });
        archive.Resources["broken.gdtf"] = [1, 2, 3];
        archive.Resources["folder/file.png"] = [];
        var symdef = new Symdef("Loop");
        symdef.Geometries.Add(new Symbol(symdef));
        archive.Document.Scene.Symdefs.Add(symdef);

        var findings = archive.Validate().ToString();
        foreach (var expected in new[]
                 {
                     "elevation", "overlap with", "ID 101 is used by 2", "no DMX mode 'none'", "'missing.gdtf' is not in", "Classing refers", "already used by",
                     "multipatch parent must not", "'broken.gdtf' cannot be read", "'folder/file.png' is not a valid", "contains itself"
                 })
            Assert.Contains(expected, findings);
        Assert.DoesNotContain("at Fixture[Parallel]", findings);
    }

    [Fact]
    public void SaveReplacesAFileOnlyWhenItSucceeds()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var path = Path.Combine(folder, "scene.mvr");
            var archive = TestScene.CreateSimple();
            archive.Save(path);
            archive.Document.Scene.Layers[0].Name = "New";
            archive.Save(path);
            Assert.Equal("New", MvrArchive.Load(path).Archive.Document.Scene.Layers[0].Name);

            archive.Document.Scene.Layers[0].Children[0].Matrix = MvrMatrix.CreateTranslation(double.NaN, 0, 0);
            Assert.ThrowsAny<Exception>(() => archive.Save(path));
            Assert.Equal("New", MvrArchive.Load(path).Archive.Document.Scene.Layers[0].Name);
            Assert.Single(Directory.GetFiles(folder));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void UnreadableArchives()
    {
        Assert.Throws<MvrReadException>(() => MvrArchive.Load(new MemoryStream([1, 2, 3])));
        var empty = new MemoryStream();
        using (new ZipArchive(empty, ZipArchiveMode.Create, true)) { }
        Assert.Throws<MvrReadException>(() => MvrArchive.Load(empty));
    }

    // ---- Real files -------------------------------------------------------------------------------------------------

    public static TheoryData<string> SceneNames() => new(TestData.Scenes().Select(p => Path.GetFileName(p)).DefaultIfEmpty(""));

    [Theory]
    [MemberData(nameof(SceneNames))]
    public void RealFileRoundTrips(string name)
    {
        Assert.SkipWhen(name.Length == 0, "No files in TestData/External/scenes");
        var path = TestData.Scenes().Single(p => Path.GetFileName(p) == name);
        var result = MvrArchive.Load(path);
        Assert.False(result.HasErrors, string.Join("\n", result.Diagnostics));

        var saved = result.Archive.ToArray();
        var again = MvrArchive.Load(new MemoryStream(saved));
        Assert.False(again.HasErrors);
        foreach (var (file, content) in result.Archive.Resources) Assert.True(content.AsSpan().SequenceEqual(again.Archive.Resources[file]), file);

        XDocument Root(Stream stream)
        {
            using var zip = new ZipArchive(stream);
            using var entry = zip.GetEntry(MvrArchive.RootFileName)!.Open();
            return XDocument.Load(entry);
        }

        using var original = File.OpenRead(path);
        var written = Root(new MemoryStream(saved));
        Assert.Equal(Describe(Root(original).Root!), Describe(written.Root!));
        Assert.Empty(TestData.ValidateXsd(written));
    }

    /// <summary>
    /// All values with their place, without what may differ: order of different elements, number format, empty elements,
    /// and values that equal the default.
    /// </summary>
    private static List<string> Describe(XElement root)
    {
        var lines = new List<string>();
        Visit(root, "");
        lines.Sort(StringComparer.Ordinal);
        return lines;

        void Visit(XElement element, string parent)
        {
            var name = element.Name.LocalName;
            var path = $"{parent}/{(string?)element.Attribute("uuid") ?? name}";
            // The place among elements of the same name matters, e.g. for custom commands.
            if (element.Attribute("uuid") == null && parent.Length > 0) path += "#" + element.ElementsBeforeSelf(name).Count();
            foreach (var attribute in element.Attributes().Where(a => a.Name != "verMinor" && a.Value.Length > 0))
                lines.Add($"{path}@{attribute.Name} = {Normalize(attribute.Value)}");
            var text = string.Concat(element.Nodes().OfType<XText>().Select(t => t.Value)).Trim();
            if (text.Length > 0 && name is not "FixtureIDNumeric" && !(name is "DMXInvertPan" or "DMXInvertTilt" && text == "false") && Normalize(text) != Identity)
                lines.Add($"{path} = {(name == "CustomCommand" ? text : Normalize(text))}");
            foreach (var child in element.Elements()) Visit(child, path);
        }
    }

    private static readonly string Identity = Normalize(MvrMatrix.Identity.ToString());

    // Colors are single precision, so compare six significant digits; matrices exactly.
    private static string Normalize(string text) => string.Join(",", text.Split(',').Select(part =>
    {
        var number = part.Trim('{', '}');
        return !text.Contains('{') && double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value.ToString("G6", CultureInfo.InvariantCulture)
            : string.Join("|", part.Split("}{").Select(p => double.TryParse(p.Trim('{', '}'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? (v + 0.0).ToString("R", CultureInfo.InvariantCulture) : p));
    }));
}
