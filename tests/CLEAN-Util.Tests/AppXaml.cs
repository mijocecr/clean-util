using System;
using System.IO;
using System.Xml.Linq;

namespace CLEAN_Util.Tests;

/// <summary>Locates and loads the application's App.axaml for convention tests.</summary>
internal static class AppXaml
{
    public static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    public static XDocument Load()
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
}
