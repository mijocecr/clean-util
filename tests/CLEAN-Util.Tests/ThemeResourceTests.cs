using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace CLEAN_Util.Tests;

public class ThemeResourceTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static XDocument LoadAppXaml()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        for (var depth = 0; depth < 10 && directory != null; depth++, directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "App.axaml");
            if (File.Exists(candidate))
            {
                return XDocument.Load(candidate);
            }
        }

        throw new FileNotFoundException("App.axaml was not found above the test output directory.");
    }

    [Fact]
    public void LightAndDarkThemesDefineTheSameResources()
    {
        var document = LoadAppXaml();

        var dictionaries = document
            .Descendants()
            .Where(element =>
                element.Name.LocalName == "ResourceDictionary" &&
                (string?)element.Attribute(X + "Key") is "Light" or "Dark")
            .ToDictionary(
                element => (string)element.Attribute(X + "Key")!,
                element => element
                    .Elements()
                    .Select(child => (string?)child.Attribute(X + "Key"))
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
        var document = LoadAppXaml();
        var application = Assert.Single(document.Elements(), e => e.Name.LocalName == "Application");

        Assert.Equal("Default", (string?)application.Attribute("RequestedThemeVariant"));
    }
}
