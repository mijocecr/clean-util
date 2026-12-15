using System.Collections.Generic;
using CLEAN_Util.Helpers;
using Xunit;

namespace CLEAN_Util.Tests;

public class DoctorReportTests
{
    [Fact]
    public void ToJson_ContainsStableSchemaAndFields()
    {
        var snapshot = Sample();
        var json = DoctorReport.ToJson(snapshot);

        Assert.Contains("\"schemaVersion\": 1", json);
        Assert.Contains("\"generatedAtUtc\"", json);
        Assert.Contains("\"profile\"", json);
        Assert.Contains("\"packageManagerLock\"", json);
        Assert.Contains("\"tools\"", json);
        Assert.Contains("\"scopes\"", json);
        Assert.Contains("\"permissions\"", json);
    }

    [Fact]
    public void ToText_IncludesKeySections()
    {
        var text = DoctorReport.ToText(Sample());

        Assert.Contains("CLEAN-Util doctor", text);
        Assert.Contains("System", text);
        Assert.Contains("User / privileges", text);
        Assert.Contains("Package manager lock", text);
        Assert.Contains("Tools", text);
        Assert.Contains("Scopes", text);
        Assert.Contains("Permissions / paths", text);
        Assert.Contains("No cleanup actions were executed", text);
    }

    private static DoctorSnapshot Sample()
    {
        return new DoctorSnapshot(
            SchemaVersion: DoctorReport.SchemaVersion,
            GeneratedAtUtc: "2026-12-15T00:00:00+00:00",
            Version: "0.1.0",
            Runtime: ".NET",
            OsDescription: "Linux",
            Kernel: "6.0.0-test",
            Architecture: "X64",
            User: "tester",
            IsRoot: false,
            Groups: new[] { "tester", "wheel" },
            CanUseSudo: true,
            SudoBinaryPresent: true,
            SudoReason: "User is in a sudo-capable group.",
            Profile: new DoctorProfile("arch", "Arch", "Arch Linux", "", "pacman", "pacman", "btrfs", "/dev/sda2", "/", "rw"),
            Disk: new DoctorDisk("/", true, 100, 50),
            PackageManagerLock: new DoctorLockStatus("pacman", "Free", false, "No package-manager activity was detected."),
            Tools: new[] { new DoctorTool("sudo", true, "/usr/bin/sudo", "sudo 1.9") },
            CachePaths: new[] { new DoctorCachePath("User cache", "/home/tester/.cache", true, false) },
            Scopes: new[] { new DoctorScopeStatus("flatpak", true, "available", null, "user") },
            Permissions: new[] { new DoctorPermissionCheck("User config", "/home/tester/.config", true, "0755") },
            Notes: new[] { "No cleanup actions were executed. Cache sizes were not measured." });
    }
}
