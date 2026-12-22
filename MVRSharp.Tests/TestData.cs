using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;

namespace MVRSharp.Tests;

/// <summary>
/// Files that are not part of the repository: the official schema, see scripts/fetch-testdata.sh, and any real .mvr files
/// put into TestData/External/scenes. Tests that need them are skipped when they are missing.
/// </summary>
internal static class TestData
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "TestData", "External");

    public static IEnumerable<string> Scenes() =>
        Directory.Exists(Path.Combine(Folder, "scenes")) ? Directory.GetFiles(Path.Combine(Folder, "scenes"), "*.mvr") : [];

    private static readonly Lazy<XmlSchemaSet?> Schema = new(() =>
    {
        var path = Path.Combine(Folder, "mvr.xsd");
        if (!File.Exists(path)) return null;
        var set = new XmlSchemaSet();
        using var reader = XmlReader.Create(path);
        set.Add(null, reader);
        set.Compile();
        return set;
    });

    public static List<string> ValidateXsd(XDocument document)
    {
        Assert.SkipWhen(Schema.Value == null, "mvr.xsd is missing, run scripts/fetch-testdata.sh");
        var copy = new XDocument(document);
        // The schema lacks things the text of the spec defines: the content of Gobo and ScaleHandeling and of user data.
        foreach (var gobo in copy.Descendants("Gobo")) gobo.RemoveNodes();
        foreach (var scale in copy.Descendants("ScaleHandeling")) scale.RemoveNodes();
        foreach (var data in copy.Descendants("Data")) data.RemoveNodes();
        var errors = new List<string>();
        copy.Validate(Schema.Value!, (_, e) => errors.Add(e.Message));
        return errors.Distinct().ToList();
    }
}
