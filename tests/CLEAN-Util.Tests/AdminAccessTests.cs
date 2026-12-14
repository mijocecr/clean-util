using CLEAN_Util.Models;
using Xunit;

namespace CLEAN_Util.Tests;

public class AdminAccessTests
{
    [Fact]
    public void UserOnlyModeDoesNotEnableSystemModules()
    {
        Assert.False(AdminAccess.SystemModulesEnabled(false));
        Assert.Equal("Mode: User only", AdminAccess.ModeText(false));
    }

    [Fact]
    public void AdministratorModeEnablesSystemModules()
    {
        Assert.True(AdminAccess.SystemModulesEnabled(true));
        Assert.Equal("Mode: Administrator / audit", AdminAccess.ModeText(true));
    }

    [Fact]
    public void PrivilegeLabelMakesOptionalSudoVisible()
    {
        Assert.Equal("User only", AdminAccess.PrivilegeLabel(false, false));
        Assert.Equal("User only (sudo available)", AdminAccess.PrivilegeLabel(false, true));
        Assert.Equal("Administrator", AdminAccess.PrivilegeLabel(true, true));
    }
}
