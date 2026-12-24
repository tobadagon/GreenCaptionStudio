using CaptionStudio.App.Services.Discovery;
using Xunit;

namespace CaptionStudio.Tests;

/// <summary>
/// Tests for <see cref="SandboxieIniParser"/>: text in, box names out. No
/// file is opened and none of these tests touch the real system.
/// </summary>
public class SandboxieIniParserTests
{
    [Fact]
    public void SimpleFile_ReturnsBoxesInFileOrder()
    {
        const string ini = "[Box1]\r\nKey=Value\r\n[Box2]\r\nOther=1\r\n";

        Assert.Equal(["Box1", "Box2"], SandboxieIniParser.GetBoxNames(ini));
    }

    [Fact]
    public void AcceptsLfLineEndings()
    {
        const string ini = "[Box1]\nKey=Value\n[Box2]\n";

        Assert.Equal(["Box1", "Box2"], SandboxieIniParser.GetBoxNames(ini));
    }

    [Fact]
    public void AcceptsMixedLineEndings()
    {
        const string ini = "[Box1]\r\n[Box2]\n[Box3]\r\n";

        Assert.Equal(["Box1", "Box2", "Box3"], SandboxieIniParser.GetBoxNames(ini));
    }

    [Fact]
    public void HeaderWithSurroundingWhitespace_IsAccepted()
    {
        const string ini = "   [Box1]   \r\n  \t[Box2]\t \r\n";

        Assert.Equal(["Box1", "Box2"], SandboxieIniParser.GetBoxNames(ini));
    }

    [Fact]
    public void LeadingByteOrderMark_IsIgnored()
    {
        const string ini = "\uFEFF[Box1]\r\n[Box2]\r\n";

        Assert.Equal(["Box1", "Box2"], SandboxieIniParser.GetBoxNames(ini));
    }

    [Fact]
    public void InternalSections_AreLeftOut()
    {
        const string ini =
            "[GlobalSettings]\r\n" +
            "[UserSettings_1]\r\n" +
            "[UserSettings_Foo]\r\n" +
            "[Template]\r\n" +
            "[Template_Custom]\r\n" +
            "[TemplateSettings]\r\n" +
            "[DefaultTemplates]\r\n" +
            "[Box1]\r\n";

        Assert.Equal(["Box1"], SandboxieIniParser.GetBoxNames(ini));
    }

    [Fact]
    public void InternalSectionNames_MatchIgnoringCase()
    {
        const string ini =
            "[globALSETTINGS]\r\n" +
            "[UserSettings_X]\r\n" +
            "[template]\r\n" +
            "[Template_2]\r\n" +
            "[TEMPLATESettings]\r\n" +
            "[defaulttemplates]\r\n";

        Assert.Empty(SandboxieIniParser.GetBoxNames(ini));
    }

    [Fact]
    public void DuplicateSections_KeepTheFirstOccurrenceOnly()
    {
        const string ini = "[Box1]\r\n[Box2]\r\n[Box1]\r\n";

        Assert.Equal(["Box1", "Box2"], SandboxieIniParser.GetBoxNames(ini));
    }

    [Fact]
    public void Comments_AreIgnored()
    {
        const string ini = "# comment\r\n; another\r\n   # indented comment\r\n[Box1]\r\n";

        Assert.Equal(["Box1"], SandboxieIniParser.GetBoxNames(ini));
    }

    [Fact]
    public void MalformedHeaders_AreIgnored()
    {
        const string ini = "[Unclosed\r\n[]\r\n[   ]\r\n[Box1\r\n[Box2]\r\n";

        Assert.Equal(["Box2"], SandboxieIniParser.GetBoxNames(ini));
    }

    [Fact]
    public void KeysAndValues_AreNotTreatedAsSections()
    {
        const string ini = "Key=[Value]\r\nNotAHeader\r\n[Box1]\r\n";

        Assert.Equal(["Box1"], SandboxieIniParser.GetBoxNames(ini));
    }

    [Fact]
    public void EmptyText_ReturnsEmptyList()
    {
        Assert.Empty(SandboxieIniParser.GetBoxNames(""));
    }

    [Fact]
    public void TextWithoutSections_ReturnsEmptyList()
    {
        const string ini = "Key=Value\r\n# nothing here\r\n";

        Assert.Empty(SandboxieIniParser.GetBoxNames(ini));
    }
}