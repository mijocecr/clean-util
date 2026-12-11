using CLEAN_Util.Services;
using Xunit;

namespace CLEAN_Util.Tests;

public class SnapServiceTests
{
    [Fact]
    public void ParsesADisabledRevision()
    {
        const string line =
            "firefox 120.0.1-1 3724 latest/stable mozilla disabled";

        Assert.True(SnapService.TryParseListLine(line, out var revision));
        Assert.Equal("firefox", revision.Name);
        Assert.Equal(3724, revision.Revision);
        Assert.Equal("120.0.1-1", revision.Version);
        Assert.Equal("disabled", revision.Notes);
        Assert.True(revision.IsDisabled);
    }

    [Fact]
    public void ParsesDisabledAmongOtherNotes()
    {
        const string line =
            "vlc 3.0.20 5678 latest/stable videolan classic,disabled";

        Assert.True(SnapService.TryParseListLine(line, out var revision));
        Assert.True(revision.IsDisabled);
        Assert.Equal("classic,disabled", revision.Notes);
    }

    [Fact]
    public void KeepsAnEnabledRevision()
    {
        const string line =
            "firefox 120.0.1-1 3725 latest/stable mozilla -";

        Assert.True(SnapService.TryParseListLine(line, out var revision));
        Assert.False(revision.IsDisabled);
    }

    [Fact]
    public void RejectsTheHeaderAndMalformedRows()
    {
        Assert.False(SnapService.TryParseListLine(
            "Name Version Rev Tracking Publisher Notes", out _));

        Assert.False(SnapService.TryParseListLine(
            "firefox 120.0 not-a-number latest/stable mozilla disabled", out _));

        Assert.False(SnapService.TryParseListLine("firefox 120.0", out _));
        Assert.False(SnapService.TryParseListLine("", out _));
    }

    [Theory]
    [InlineData("firefox;rm -rf /", false)]
    [InlineData("Firefox", false)]
    [InlineData("-bad", false)]
    [InlineData("../escape", false)]
    [InlineData("firefox", true)]
    [InlineData("code-insiders", true)]
    [InlineData("0ad", true)]
    public void ValidatesSnapNamesBeforeBuildingCommands(string name, bool expected)
    {
        Assert.Equal(expected, SnapService.IsSafeSnapName(name));
    }

    [Theory]
    [InlineData("disabled", true)]
    [InlineData("classic, disabled", true)]
    [InlineData("DISABLED", true)]
    [InlineData("-", false)]
    [InlineData("classic", false)]
    [InlineData("", false)]
    public void DetectsTheDisabledNote(string notes, bool expected)
    {
        Assert.Equal(expected, SnapService.IsDisabled(notes));
    }
}
