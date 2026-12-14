using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace CLEAN_Util.Tests;

/// <summary>
/// The GUI must open without requesting a password and leave administrator
/// access as an explicit, opt-in action.
/// </summary>
public class UserModeUiTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void WindowOffersAnOptInAdminButton()
    {
        var document = XDocument.Load(Find("MainWindow.axaml"));
        var button = document.Descendants()
            .Single(element => (string?)element.Attribute(X + "Name") == "EnableAdminButton");

        Assert.Equal("OnEnableAdminClick", (string?)button.Attribute("Click"));
        Assert.Equal("False", (string?)button.Attribute("IsVisible"));
    }

    [Fact]
    public void SnapshotsStartLockedUntilAdminAccessIsEnabled()
    {
        var document = XDocument.Load(Find("MainWindow.axaml"));
        var tab = document.Descendants()
            .Single(element => (string?)element.Attribute(X + "Name") == "SnapshotsTab");

        Assert.Equal("False", (string?)tab.Attribute("IsEnabled"));
    }

    [Fact]
    public void StatusBarStartsInUserOnlyMode()
    {
        var document = XDocument.Load(Find("MainWindow.axaml"));
        var status = document.Descendants()
            .Single(element => (string?)element.Attribute(X + "Name") == "StatusBarText");

        Assert.Equal("Mode: User only", (string?)status.Attribute("Text"));
    }

    private static string Find(string fileName)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        for (var depth = 0; depth < 10 && directory != null; depth++, directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, fileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException($"{fileName} was not found above the test output directory.");
    }
}
