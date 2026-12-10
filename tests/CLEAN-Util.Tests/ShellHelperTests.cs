using CLEAN_Util.Helpers;
using Xunit;

namespace CLEAN_Util.Tests;

public class ShellHelperTests
{
    [Theory]
    [InlineData("abc", "'abc'")]
    [InlineData("a'b", "'a'\\''b'")]
    [InlineData("/tmp/with space", "'/tmp/with space'")]
    public void QuoteWrapsValueForBash(string value, string expected)
    {
        Assert.Equal(expected, ShellHelper.Quote(value));
    }

    [Theory]
    [InlineData("password = hunter2", "password = ****")]
    [InlineData("--password=hunter2", "--password=****")]
    [InlineData("https://user:secret@example.com/repo", "https://user:****@example.com/repo")]
    public void RedactSecretsHidesCredentials(string command, string expected)
    {
        Assert.Equal(expected, ShellHelper.RedactSecrets(command));
    }
}
