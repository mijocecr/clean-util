using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace CLEAN_Util.Tests;

/// <summary>
/// Guards the dashboard layout rule: every list keeps a visible, scrollable
/// area even when it is empty, filtered, or the window is at its minimum size.
/// </summary>
public class ListLayoutTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    public static TheoryData<string> Panels => new()
    {
        "ItemsRowsPanel",
        "SnapshotRowsPanel",
        "LargeFileRowsPanel"
    };

    [Theory]
    [MemberData(nameof(Panels))]
    public void ListsKeepAStarSizedScrollPane(string panelName)
    {
        var document = XDocument.Load(Find("MainWindow.axaml"));

        var panel = document.Descendants()
            .Single(element => (string?)element.Attribute(X + "Name") == panelName);
        var scroll = panel.Ancestors()
            .First(element => element.Name.LocalName == "ScrollViewer");

        var classes = ((string?)scroll.Attribute("Classes"))?
            .Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];
        Assert.Contains("ListPane", classes);
        Assert.Equal("2", (string?)scroll.Attribute("Grid.Row"));

        var grid = scroll.Parent;
        Assert.NotNull(grid);
        Assert.Equal("Grid", grid!.Name.LocalName);

        var rows = ((string?)grid.Attribute("RowDefinitions"))?
            .Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(row => row.Trim())
            .ToArray() ?? [];
        Assert.Equal("*", rows.Last());
    }

    [Fact]
    public void ListPaneReservesAMinimumHeight()
    {
        var document = XDocument.Load(Find("MainWindow.axaml"));

        var style = document.Descendants()
            .Single(element =>
                element.Name.LocalName == "Style" &&
                (string?)element.Attribute("Selector") == "ScrollViewer.ListPane");
        var minHeight = style.Descendants()
            .Single(element =>
                element.Name.LocalName == "Setter" &&
                (string?)element.Attribute("Property") == "MinHeight");

        double value = double.Parse((string)minHeight.Attribute("Value")!);
        Assert.True(value >= 56, $"ListPane MinHeight is {value}; it must reserve visible space.");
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
