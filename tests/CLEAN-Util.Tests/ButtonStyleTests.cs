using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace CLEAN_Util.Tests;

public class ButtonStyleTests
{
    [Theory]
    [InlineData("Button")]
    [InlineData("ToggleButton")]
    public void GlobalButtonStylesCenterTheirContent(string selector)
    {
        var document = AppXaml.Load();

        var styles = document
            .Descendants()
            .Where(element =>
                element.Name.LocalName == "Style" &&
                (string?)element.Attribute("Selector") == selector)
            .ToArray();

        var style = Assert.Single(styles);

        var setters = style
            .Elements()
            .Where(element => element.Name.LocalName == "Setter")
            .ToDictionary(
                element => (string)element.Attribute("Property")!,
                element => (string?)element.Attribute("Value"));

        Assert.Equal("Center", setters.GetValueOrDefault("HorizontalContentAlignment"));
        Assert.Equal("Center", setters.GetValueOrDefault("VerticalContentAlignment"));
    }
}
