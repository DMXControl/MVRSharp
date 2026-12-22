using System.Xml.Linq;
using GDTFSharp.Types;
using MVRSharp.Models;
using MVRSharp.Serialization;
using MVRSharp.Types;

namespace MVRSharp.Tests;

public class SceneTests
{
    private static MvrReadResult Read(string layers, string auxData = "", string version = "verMajor=\"1\" verMinor=\"6\"", bool strict = false) => MvrReader.Read(
        $"""<GeneralSceneDescription {version} provider="P" providerVersion="1"><Scene><AUXData>{auxData}</AUXData><Layers><Layer name="L" uuid="BEF95EB8-98AC-4217-B10D-FB4B83381300"><ChildList>{layers}</ChildList></Layer></Layers></Scene></GeneralSceneDescription>""",
        new MvrReadOptions { Strict = strict });

    [Fact]
    public void FullSceneRoundTripsWithoutChanges()
    {
        var original = TestScene.CreateFull();
        var loaded = TestScene.SaveAndLoad(original);
        Assert.Equal(MvrWriter.WriteToString(original.Document), MvrWriter.WriteToString(loaded.Document));
        Assert.Equal(original.Resources.Keys.Order(), loaded.Resources.Keys.Order());
    }

    [Fact]
    public void FullSceneConformsToTheOfficialSchema() => Assert.Empty(TestData.ValidateXsd(MvrWriter.ToXDocument(TestScene.CreateFull().Document)));

    [Fact]
    public void ReferencesAreResolved()
    {
        var scene = TestScene.SaveAndLoad(TestScene.CreateFull()).Document.Scene;
        var fixture = scene.AllFixtures().First();
        Assert.Same(scene.Classes[0], fixture.Class!.Target);
        Assert.Same(scene.Positions[0], fixture.Position!.Target);
        Assert.Same(scene.Layers[0].Children[0], fixture.Focus!.Target);
        Assert.Same(scene.MappingDefinitions[0], fixture.Mappings[0].Definition.Target);
        Assert.Same(fixture, ((Fixture)fixture.Children[0]).Multipatch!.Target);
        var truss = scene.AllObjects().OfType<Truss>().Single();
        Assert.Same(fixture, truss.Connections[0].ToObject.Target);
        Assert.Same(scene.Symdefs[1], ((Symbol)truss.Geometries[0]).Symdef.Target);
    }

    [Fact]
    public void AbsoluteMatrixIncludesGroupsAndLayer()
    {
        var scene = TestScene.CreateFull().Document.Scene;
        var fixture = scene.AllFixtures().First();
        Assert.Equal(6020.9392, fixture.AbsoluteMatrix.O1, 1e-6);
        Assert.Equal(2938.588955, fixture.AbsoluteMatrix.O2, 1e-6);
        Assert.Equal(6178.634459, fixture.AbsoluteMatrix.O3, 1e-6);
        Assert.Same(scene.Layers[0], fixture.Children[0].Layer);
    }

    [Fact]
    public void UnknownContentIsKept()
    {
        var result = Read("""
                          <Fixture name="F" uuid="BEF95EB8-98AC-4217-B10D-FB4B83381301" vendor="x">
                            <Vendor a="1"><B/></Vendor><Vendor a="2"/>
                            <Addresses><Address break="0">1</Address><Special>7</Special></Addresses>
                            <UnitNumber>twelve</UnitNumber>
                            <ChildList><Laser name="new"/></ChildList>
                          </Fixture>
                          """);
        Assert.Contains(result.Diagnostics, d => d is { Severity: MvrDiagnosticSeverity.Error } && d.Message.Contains("twelve"));
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("Vendor") && d.Message.Contains("2 times"));

        var written = MvrWriter.ToXDocument(result.Document).Descendants("Fixture").Single();
        Assert.Equal("x", (string?)written.Attribute("vendor"));
        Assert.Equal(2, written.Elements("Vendor").Count());
        Assert.Equal("7", written.Element("Addresses")!.Element("Special")!.Value);
        Assert.Equal("twelve", written.Elements("UnitNumber").Single().Value);
        Assert.NotNull(written.Element("ChildList")!.Element("Laser"));
    }

    [Fact]
    public void AssignedValueReplacesAnUnreadableOne()
    {
        var result = Read("""<Fixture uuid="BEF95EB8-98AC-4217-B10D-FB4B83381301"><UnitNumber>twelve</UnitNumber></Fixture>""");
        result.Document.Scene.AllFixtures().Single().UnitNumber = 12;
        Assert.Equal("12", MvrWriter.ToXDocument(result.Document).Descendants("UnitNumber").Single().Value);
    }

    [Fact]
    public void MissingTargetKeepsTheUuid()
    {
        var result = Read("""<Fixture uuid="BEF95EB8-98AC-4217-B10D-FB4B83381301"><Position>BEF95EB8-98AC-4217-B10D-FB4B83381399</Position></Fixture>""");
        Assert.Contains(result.Diagnostics, d => d.Severity == MvrDiagnosticSeverity.Warning && d.Message.Contains("Position"));
        Assert.Null(result.Document.Scene.AllFixtures().Single().Position!.Target);
        Assert.Contains("<Position>BEF95EB8-98AC-4217-B10D-FB4B83381399</Position>", MvrWriter.WriteToString(result.Document));
        Assert.False(MVRSharp.Validation.MvrValidator.Validate(result.Document).IsValid);
    }

    [Fact]
    public void ReadsTheVariantsOfTheSpecExamples()
    {
        var result = Read("""
                          <Fixture uuid="BEF95EB8-98AC-4217-B10D-FB4B83381301">
                            <Addresses><Address break="1">2.5</Address><Network Interface="ethernet_1" IPv4="192.168.11.5" DHCP="on"/></Addresses>
                          </Fixture>
                          """,
            """<MappingDefinition name="M" uuid="BEF95EB8-98AC-4217-B10D-FB4B83381302"><SizeX>1</SizeX><SizeY>1</SizeY><ScaleHandeling Enum="KeepSizeCenter"/></MappingDefinition>""");
        Assert.Empty(result.Diagnostics);
        var fixture = result.Document.Scene.AllFixtures().Single();
        Assert.Equal(517, fixture.Addresses[0].DmxAddress.Absolute);
        Assert.Equal(1, fixture.Addresses[0].Break);
        Assert.Equal("ethernet_1", fixture.Networks[0].Geometry);
        Assert.Equal("192.168.11.5", fixture.Networks[0].IPv4!.ToString());
        Assert.True(fixture.Networks[0].Dhcp);
        Assert.Equal(ScaleHandling.KeepSizeCenter, result.Document.Scene.MappingDefinitions[0].ScaleHandling);
    }

    [Fact]
    public void OlderVersionIsWrittenAsCurrent()
    {
        var result = Read("""<Fixture uuid="BEF95EB8-98AC-4217-B10D-FB4B83381301"><FixtureID>42</FixtureID><FixtureTypeId>0</FixtureTypeId></Fixture>""", version: "verMajor=\"1\" verMinor=\"5\"");
        Assert.Equal(new Version(1, 5), result.Document.Version);
        var root = MvrWriter.ToXDocument(result.Document).Root!;
        Assert.Equal("6", (string?)root.Attribute("verMinor"));
        Assert.Equal("42", root.Descendants("FixtureIDNumeric").Single().Value);
    }

    [Fact]
    public void StrictModeThrowsOnTheFirstError()
    {
        var e = Assert.Throws<MvrReadException>(() => Read("""<Fixture name="F" uuid="nonsense"/>""", strict: true));
        Assert.Equal(1, e.Diagnostic!.Line);
        Assert.Contains("Fixture[F]", e.Message);
    }

    [Fact]
    public void NoXmlOrWrongRoot()
    {
        Assert.Throws<MvrReadException>(() => MvrReader.Read("<a>"));
        Assert.Throws<MvrReadException>(() => MvrReader.Read("<GDTF/>"));
    }

    [Fact]
    public void ObjectsHaveOneParent()
    {
        var (a, b) = (new GroupObject("a"), new GroupObject("b"));
        a.Children.Add(b);
        Assert.Same(a, b.Parent);
        Assert.Throws<InvalidOperationException>(() => new Layer().Children.Add(b));
        Assert.Throws<InvalidOperationException>(() => b.Children.Add(a));
        a.Children.Remove(b);
        Assert.Null(b.Parent);
    }
}
