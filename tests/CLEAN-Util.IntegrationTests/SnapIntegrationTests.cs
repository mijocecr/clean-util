using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CLEAN_Util.Models;
using CLEAN_Util.Services;
using Xunit;

namespace CLEAN_Util.IntegrationTests;

/// <summary>
/// Exercises `snap list --all` through a fake snap CLI. Only revisions marked
/// disabled may be offered; the active revision is never returned.
/// </summary>
public class SnapIntegrationTests
{
    [Fact]
    public async Task OffersOnlyDisabledRevisions()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        using var sandbox = new TestSandbox();
        sandbox.AddFakeSudo();
        Credenciales.AdminPassword = "test-password";

        sandbox.AddExecutable(
            "snap",
            """
            cat <<'EOF'
            Name Version Rev Tracking Publisher Notes
            firefox 120.0.1-1 3724 latest/stable mozilla disabled
            firefox 121.0-1 3726 latest/stable mozilla -
            vlc 3.0.20 5678 latest/stable videolan classic
            EOF
            """);

        var revisions = await SnapService.ListDisabledRevisionsAsync(
            new Progress<string>(), CancellationToken.None);

        var revision = Assert.Single(revisions);
        Assert.Equal("firefox", revision.Name);
        Assert.Equal(3724, revision.Revision);
        Assert.True(revision.IsDisabled);
        Assert.DoesNotContain(revisions, item => !item.IsDisabled);
        Assert.Contains("snap list --all --unicode=never", sandbox.ReadLog());
    }

    [Fact]
    public async Task ReportsAMissingSudoCredentialWithoutRunningSnap()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        using var sandbox = new TestSandbox();
        sandbox.AddFakeSudo();
        sandbox.AddExecutable("snap", "printf 'should not run\\n'");

        Credenciales.Clear();
        var revisions = await SnapService.ListDisabledRevisionsAsync(
            new Progress<string>(), CancellationToken.None);

        Assert.Empty(revisions);
        Assert.DoesNotContain(sandbox.CommandLog, line => line.Contains("snap list", StringComparison.Ordinal));
    }
}
