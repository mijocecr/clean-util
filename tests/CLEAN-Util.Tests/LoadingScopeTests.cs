using CLEAN_Util.Helpers;
using Xunit;

namespace CLEAN_Util.Tests;

public class LoadingScopeTests
{
    [Fact]
    public void DisposeRunsTheCleanupOnlyOnce()
    {
        var calls = 0;
        var scope = new LoadingScope(() => calls++);

        scope.Dispose();
        scope.Dispose();

        Assert.Equal(1, calls);
    }
}
