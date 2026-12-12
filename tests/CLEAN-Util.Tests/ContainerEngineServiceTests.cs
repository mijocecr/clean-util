using System.IO;
using CLEAN_Util.Services;
using Xunit;

namespace CLEAN_Util.Tests;

public class ContainerEngineServiceTests
{
    private const string FullId =
        "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    [Fact]
    public void ParsesAContainerLine()
    {
        string line = $"{FullId}\tweb\tExited (0) 2 days ago\tnginx:latest";

        Assert.True(ContainerEngineService.TryParseContainerLine(line, out var container));
        Assert.Equal(FullId, container.Id);
        Assert.Equal("web", container.Name);
        Assert.Equal("Exited (0) 2 days ago", container.Status);
        Assert.Equal("nginx:latest", container.Image);
    }

    [Fact]
    public void RejectsMalformedContainerLines()
    {
        Assert.False(ContainerEngineService.TryParseContainerLine("", out _));
        Assert.False(ContainerEngineService.TryParseContainerLine(
            $"bad;id\tweb\tExited\tnginx:latest", out _));
        Assert.False(ContainerEngineService.TryParseContainerLine($"{FullId}\tweb\tExited", out _));
    }

    [Fact]
    public void ParsesADanglingImageLine()
    {
        const string line =
            "sha256:021f268e8b13dc535b586bd41b01eafcabd4a4b83a05375d2adc7c38a6239a67\t374MB";

        Assert.True(ContainerEngineService.TryParseImageLine(line, out var image));
        Assert.Equal(
            "sha256:021f268e8b13dc535b586bd41b01eafcabd4a4b83a05375d2adc7c38a6239a67",
            image.Id);
        Assert.Equal("374MB", image.SizeText);
    }

    [Fact]
    public void RejectsMalformedImageLines()
    {
        Assert.False(ContainerEngineService.TryParseImageLine("", out _));
        Assert.False(ContainerEngineService.TryParseImageLine("not-an-id\t374MB", out _));
        Assert.False(ContainerEngineService.TryParseImageLine("sha256:abc", out _));
    }

    [Fact]
    public void ParsesDockerSystemDfJson()
    {
        const string line =
            """{"Type":"Build Cache","TotalCount":"2","Active":"0","Size":"1.5GB","Reclaimable":"1.0GB (66%)"}""";

        Assert.True(ContainerEngineService.TryParseSystemDfLine(line, out var entry));
        Assert.Equal("Build Cache", entry.Type);
        Assert.Equal("1.0GB (66%)", entry.ReclaimableText);
        Assert.Equal(1_000_000_000, entry.ReclaimableBytes);
    }

    [Fact]
    public void RejectsNonDockerJson()
    {
        Assert.False(ContainerEngineService.TryParseSystemDfLine("not json", out _));
        Assert.False(ContainerEngineService.TryParseSystemDfLine("""{"Size":"1GB"}""", out _));
    }

    [Fact]
    public void ParsesTheFallbackDockerSystemDfTable()
    {
        const string line = "Build Cache     2    0    1.5GB    1.0GB (66%)";

        Assert.True(ContainerEngineService.TryParseSystemDfTableLine(line, out var entry));
        Assert.Equal("Build Cache", entry.Type);
        Assert.Equal(1_000_000_000, entry.ReclaimableBytes);
    }

    [Fact]
    public void ParsesAPodmanSystemDfTableWithoutPercentages()
    {
        const string line = "Build Cache     2    0    1.5GB    1.0GB";

        Assert.True(ContainerEngineService.TryParseSystemDfTableLine(line, out var entry));
        Assert.Equal("Build Cache", entry.Type);
        Assert.Equal(1_000_000_000, entry.ReclaimableBytes);
    }

    [Fact]
    public void ParsesContainerEngineJsonWithAnyPropertyCase()
    {
        const string line =
            """{"type":"Build Cache","total":"2","active":"0","size":"1.5GB","reclaimable":"1.0GB"}""";

        Assert.True(ContainerEngineService.TryParseSystemDfLine(line, out var entry));
        Assert.Equal("Build Cache", entry.Type);
        Assert.Equal(1_000_000_000, entry.ReclaimableBytes);
    }

    [Fact]
    public void RejectsOtherDockerSystemDfTableRows()
    {
        Assert.False(ContainerEngineService.TryParseSystemDfTableLine(
            "Images    9    0    1.397GB    1.113GB (79%)", out _));
        Assert.False(ContainerEngineService.TryParseSystemDfTableLine("Build Cache", out _));
    }

    [Theory]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", true)]
    [InlineData("0123456789ab", true)]
    [InlineData("sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", true)]
    [InlineData("0123456789a", false)]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdeg", false)]
    [InlineData("../containers", false)]
    [InlineData("", false)]
    public void ValidatesContainerIdsBeforeBuildingCommands(string value, bool expected)
    {
        Assert.Equal(expected, ContainerEngineService.IsSafeContainerId(value));
    }

    [Theory]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", true)]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcde", false)]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdeg", false)]
    [InlineData("ollama", false)]
    public void DetectsAnonymousVolumeNames(string name, bool expected)
    {
        Assert.Equal(expected, ContainerEngineService.IsAnonymousVolume(name));
    }

    [Fact]
    public void ResolvesEngineSpecificContainerDirectories()
    {
        var podman = new ContainerAccess("podman", true, false, "/data", "");
        var docker = new ContainerAccess("docker", true, false, "/var/lib/docker", "");

        Assert.Equal(
            Path.Combine("/data", "overlay-containers", FullId),
            ContainerEngineService.GetContainerDirectory(podman, FullId));
        Assert.Equal(
            Path.Combine("/var/lib/docker", "containers", FullId),
            ContainerEngineService.GetContainerDirectory(docker, FullId));
    }

    [Fact]
    public void UsesEngineSpecificStoppedContainerFilters()
    {
        string docker = ContainerEngineService.StoppedContainerFilter("docker");
        string podman = ContainerEngineService.StoppedContainerFilter("podman");

        Assert.Contains("status=dead", docker);
        Assert.DoesNotContain("status=dead", podman);
        Assert.Contains("status=initialized", podman);
        Assert.Contains("status=created", podman);
        Assert.Contains("status=exited", podman);
    }
}
