using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace CLEAN_Util.Tests;

/// <summary>
/// The settings editor must be reachable without admin access and expose every
/// persisted preference. Passwords and sudo paths are never part of it.
/// </summary>
public class SettingsUiTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void HeaderOffersTheSettingsEditor()
    {
        var document = XDocument.Load(Find("MainWindow.axaml"));
        var button = document.Descendants()
            .Single(element => (string?)element.Attribute(X + "Name") == "SettingsButton");

        Assert.Equal("OnSettingsClick", (string?)button.Attribute("Click"));
    }

    [Fact]
    public void DialogExposesEveryPersistedPreference()
    {
        var document = XDocument.Load(Find("SettingsDialog.axaml"));
        string[] names = document.Descendants()
            .Select(element => (string?)element.Attribute(X + "Name"))
            .Where(name => name is not null)
            .Select(name => name!)
            .ToArray();

        Assert.Contains("ExcludedIdsBox", names);
        Assert.Contains("ExcludedCategoriesBox", names);
        Assert.Contains("ThresholdBox", names);
        Assert.Contains("SafeRiskRadio", names);
        Assert.Contains("ModerateRiskRadio", names);
        Assert.Contains("AdvancedRiskRadio", names);
        Assert.Contains("SettingsPathText", names);
    }

    [Fact]
    public void DialogExplainsThatSecretsAreNotStored()
    {
        string xaml = File.ReadAllText(Find("SettingsDialog.axaml"));

        Assert.Contains("never store passwords or sudo paths", xaml);
        Assert.DoesNotContain("PasswordBox", xaml);
    }

    [Fact]
    public void AboutButtonShowsOnlyTheInfoSymbolAlignedLeft()
    {
        var document = XDocument.Load(Find("SettingsDialog.axaml"));
        var button = document.Descendants()
            .Single(element => (string?)element.Attribute("Content") is not null &&
                               ((string?)element.Attribute("Content") == "ⓘ"));

        Assert.Equal("Left", (string?)button.Attribute("HorizontalContentAlignment"));
        Assert.Null(button.Attribute("Width"));
        Assert.Equal("0", (string?)button.Attribute("Grid.Column"));

        var rightActions = document.Descendants()
            .Where(element => (string?)element.Attribute("HorizontalAlignment") == "Right")
            .Single();
        Assert.Equal("10", (string?)rightActions.Attribute("Spacing"));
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

            candidate = Path.Combine(directory.FullName, "Views", fileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException($"{fileName} was not found above the test output directory.");
    }
}
