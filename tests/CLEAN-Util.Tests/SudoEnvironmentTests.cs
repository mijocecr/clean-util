using System;
using CLEAN_Util.Helpers;
using Xunit;

namespace CLEAN_Util.Tests;

public class SudoEnvironmentTests
{
    [Fact]
    public void RootAlwaysHasAccess()
    {
        var probe = new SudoEnvironment.Probe(true, false, Array.Empty<string>(), -1, "");

        Assert.True(SudoEnvironment.HasSudoAccess(probe));
    }

    [Fact]
    public void MissingSudoBinaryDeniesAccess()
    {
        var probe = new SudoEnvironment.Probe(false, false, ["wheel"], -1, "");

        Assert.False(SudoEnvironment.HasSudoAccess(probe));
    }

    [Fact]
    public void SudoGroupGrantsAccess()
    {
        var probe = new SudoEnvironment.Probe(false, true, ["wheel"], -1, "");

        Assert.True(SudoEnvironment.HasSudoAccess(probe));
    }

    [Fact]
    public void PasswordRequiredGrantsAccess()
    {
        var probe = new SudoEnvironment.Probe(
            false, true, Array.Empty<string>(), 1, "a password is required");

        Assert.True(SudoEnvironment.HasSudoAccess(probe));
    }

    [Fact]
    public void NotAllowedToRunSudoDeniesAccess()
    {
        var probe = new SudoEnvironment.Probe(
            false, true, Array.Empty<string>(), 1, "user is not allowed to run sudo");

        Assert.False(SudoEnvironment.HasSudoAccess(probe));
    }
}
