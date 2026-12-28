using Forebill.Hcl;
using Forebill.Loading;

namespace Forebill.Tests;

public class ParserTests
{
    static object? Eval(string expression, string extra = "")
    {
        var p = TerraformLoader.Load(new Dictionary<string, string> { ["main.tf"] = $"provider \"aws\" {{\n region = \"us-east-1\"\n}}\n{extra}\nresource \"aws_vpc\" \"x\" {{\n  v = {expression}\n}}\n" });
        Assert.DoesNotContain(p.Diagnostics, d => d.Severity == Severity.Error);
        return p.Resources.Single(r => r.Address == "aws_vpc.x").Values["v"];
    }

    [Theory]
    [InlineData("1 + 2 * 3", "7")]
    [InlineData("(1 + 2) * 3", "9")]
    [InlineData("10 - 3 - 2", "5")]
    [InlineData("-2 + 5", "3")]
    [InlineData("true && !false ? \"a\" : \"b\"", "a")]
    [InlineData("1 > 2 ? 1 : 2 > 1 ? 5 : 6", "5")]
    [InlineData("\"n-${1 + 1}-$${x}\"", "n-2-${x}")]
    [InlineData("length([for x in [1, 2, 3] : x if x > 1])", "2")]
    [InlineData("{ for k, v in { a = 1, b = 2 } : k => v * 10 }[\"b\"]", "20")]
    [InlineData("lookup({ a = \"x\" }, \"b\", \"none\")", "none")]
    [InlineData("length([{ id = 1 }, { id = 2 }][*].id)", "2")]
    [InlineData("[{ id = 1 }, { id = 2 }].*.id[1]", "2")]
    [InlineData("max(1, 7, 3)", "7")]
    [InlineData("try(var.missing.deep, \"fallback\")", "fallback")]
    [InlineData("join(\",\", concat([\"a\"], [\"b\"]))", "a,b")]
    [InlineData("format(\"%s-%d\", \"web\", 3)", "web-3")]
    [InlineData("element([\"a\", \"b\"], 3)", "b")]
    public void Evaluates(string expression, string expected) => Assert.Equal(expected, Evaluator.Text(Eval(expression)));

    [Fact]
    public void Multiline_values_and_comments() => Assert.Equal("3", Evaluator.Text(Eval("length([ # first\n \"a\", // second\n /* x */ \"b\",\n \"c\",\n ])")));

    [Fact]
    public void Heredoc_keeps_its_text() => Assert.Equal("one 2\ntwo\n", Eval("<<-EOT\none ${1 + 1}\ntwo\nEOT"));

    [Fact]
    public void Loops_in_locals_do_not_hang() => Assert.IsType<Unknown>(Eval("local.a", "locals {\n a = local.b\n b = local.a\n}"));

    [Theory]
    [InlineData("resource \"aws_vpc\" \"x\" {\n a = 1", 2)]
    [InlineData("a = \n", 1)]
    [InlineData("\n\nresource \"aws_vpc\" \"x\" {\n a = [1, 2\n}", 5)]
    [InlineData("a = \"open\n", 1)]
    public void Errors_name_the_line(string text, int line) => Assert.Equal(line, Assert.Throws<HclException>(() => Parser.Parse(text, "f.tf")).Line);

    [Fact]
    public void Deep_nesting_is_an_error_not_a_crash() => Assert.Throws<HclException>(() => Parser.Parse("a = " + new string('(', 100_000), "f.tf"));
}
