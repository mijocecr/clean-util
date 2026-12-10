using System;
using System.Linq;
using Xunit;

namespace CLEAN_Util.Tests;

public class ThemeResourceTests
{
    [Fact]
    public void LightAndDarkThemesDefineTheSameResources()
    {
        var document = AppXaml.Load();

        var dictionaries = document
            .Descendants()
            .Where(element =>
                element.Name.LocalName == "ResourceDictionary" &&
                (string?)element.Attribute(AppXaml.X + "Key") is "Light" or "Dark")
            .ToDictionary(
                element => (string)element.Attribute(AppXaml.X + "Key")!,
                element => element
                    .Elements()
                    .Select(child => (string?)child.Attribute(AppXaml.X + "Key"))
                    .Where(key => key != null)
                    .Select(key => key!)
                    .OrderBy(key => key, StringComparer.Ordinal)
                    .ToArray());

        Assert.True(dictionaries.ContainsKey("Light"), "App.axaml must define a Light theme dictionary.");
        Assert.True(dictionaries.ContainsKey("Dark"), "App.axaml must define a Dark theme dictionary.");
        Assert.Equal(dictionaries["Light"], dictionaries["Dark"]);
    }

    [Fact]
    public void ApplicationFollowsTheSystemTheme()
    {
        var document = AppXaml.Load();
        var application = Assert.Single(document.Elements(), e => e.Name.LocalName == "Application");

        Assert.Equal("Default", (string?)application.Attribute("RequestedThemeVariant"));
    }
}
