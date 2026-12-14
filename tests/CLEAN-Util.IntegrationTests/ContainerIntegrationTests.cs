using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CLEAN_Util.Services;
using Xunit;

namespace CLEAN_Util.IntegrationTests;

/// <summary>
/// Exercises Docker/Podman discovery through a fake engine CLI. The service may
/// only ask the engine for stopped objects and anonymous volumes; it must never
/// build a `system prune -a` or delete tagged images.
/// </summary>
public class ContainerIntegrationTests
{
    private const string ContainerId =
        "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private const string ImageId =
        "sha256:021f268e8b13dc535b586bd41b01eafcabd4a4b83a05375d2adc7c38a6239a67";
    private const string VolumeId =
        "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    [Fact]
    public async Task RequestsOnlyStoppedContainersAndDanglingImages()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        using var sandbox = new TestSandbox();
        AddFakeDocker(sandbox);

        var access = await ContainerEngineService.DetectAsync(
            "docker", canUseRoot: false, new Progress<string>(), CancellationToken.None);
        Assert.True(access.Available, access.Message);
        Assert.False(access.AsRoot);

        var containers = await ContainerEngineService.ListStoppedContainersAsync(
            access, new Progress<string>(), CancellationToken.None);
        var container = Assert.Single(containers);
        Assert.Equal("web", container.Name);
        Assert.StartsWith("Exited", container.Status, StringComparison.Ordinal);

        var images = await ContainerEngineService.ListDanglingImagesAsync(
            access, new Progress<string>(), CancellationToken.None);
        var image = Assert.Single(images);
        Assert.Equal(ImageId, image.Id);

        string log = sandbox.ReadLog();
        Assert.Contains("--filter status=exited", log);
        Assert.Contains("--filter status=created", log);
        Assert.Contains("--filter status=dead", log);
        Assert.Contains("--filter dangling=true", log);
        Assert.DoesNotContain("status=running", log);
        Assert.DoesNotContain("system prune", log);
        Assert.DoesNotContain(" images -a", log);
    }

    [Fact]
    public async Task OffersBuildCacheButOnlyInspectsAnonymousVolumes()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        using var sandbox = new TestSandbox();
        AddFakeDocker(sandbox);

        var access = await ContainerEngineService.DetectAsync(
            "docker", canUseRoot: false, new Progress<string>(), CancellationToken.None);

        var cache = await ContainerEngineService.GetBuildCacheAsync(
            access, new Progress<string>(), CancellationToken.None);
        Assert.NotNull(cache);
        Assert.Equal("Build Cache", cache!.Type);
        Assert.Equal(1_000_000_000, cache.ReclaimableBytes);

        var volumes = await ContainerEngineService.ListAnonymousUnusedVolumesAsync(
            access, new Progress<string>(), CancellationToken.None);
        var volume = Assert.Single(volumes);
        Assert.Equal(VolumeId, volume.Name);

        string log = sandbox.ReadLog();
        Assert.Contains(VolumeId, log);
        Assert.DoesNotContain("volume inspect named-volume", log);
        Assert.DoesNotContain("--all", log);
        Assert.DoesNotContain("prune", log);
    }

    private static void AddFakeDocker(TestSandbox sandbox)
    {
        string root = Path.Combine(sandbox.Home, ".docker-root");
        Directory.CreateDirectory(root);

        sandbox.AddExecutable(
            "docker",
            $$"""
            case "$*" in
              *"info --format"*) printf '%s\n' "$HOME/.docker-root" ;;
              *"ps -a"*) printf '%s\t%s\t%s\t%s\n' "{{ContainerId}}" "web" "Exited (0) 2 hours ago" "nginx:latest" ;;
              *"inspect --format"*) exit 1 ;;
              *"images --no-trunc"*) printf '%s\t%s\n' "{{ImageId}}" "120MB" ;;
              *"system df --format"*) printf '%s\n' '{"Type":"Build Cache","TotalCount":"2","Active":"0","Size":"1.5GB","Reclaimable":"1.0GB (66%)"}' ;;
              *"system df"*) exit 1 ;;
              *"volume ls"*) printf '%s\n' "{{VolumeId}}" "named-volume" ;;
              *"volume inspect"*) printf '%s\n' "$HOME/.docker-root/volumes/anonymous" ;;
              *) exit 1 ;;
            esac
            """);
    }
}
