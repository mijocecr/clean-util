using CLEAN_Util.Services;
using Xunit;

namespace CLEAN_Util.Tests;

public class CsvParserTests
{
    [Fact]
    public void ParsesSnapperCsvRows()
    {
        const string text =
            "config;subvolume;number;default;active\n" +
            "root;/;12;no;no\n";

        var rows = CsvParser.Parse(text, ';');

        Assert.Equal(2, rows.Count);
        Assert.Equal(["config", "subvolume", "number", "default", "active"], rows[0]);
        Assert.Equal(["root", "/", "12", "no", "no"], rows[1]);
    }

    [Fact]
    public void KeepsSeparatorsInsideQuotedFields()
    {
        const string text = "root;/;12;pre;no;\"snapshot before; upgrade\"\n";

        var rows = CsvParser.Parse(text, ';');

        Assert.Single(rows);
        Assert.Equal("snapshot before; upgrade", rows[0][5]);
    }

    [Fact]
    public void UnescapesDoubleQuotes()
    {
        const string text = "\"say \"\"hello\"\"\";42\n";

        var rows = CsvParser.Parse(text, ';');

        Assert.Single(rows);
        Assert.Equal("say \"hello\"", rows[0][0]);
        Assert.Equal("42", rows[0][1]);
    }

    [Fact]
    public void HandlesCrLfLineEndings()
    {
        const string text = "a;b\r\n1;2\r\n";

        var rows = CsvParser.Parse(text, ';');

        Assert.Equal(2, rows.Count);
        Assert.Equal(["a", "b"], rows[0]);
        Assert.Equal(["1", "2"], rows[1]);
    }
}
