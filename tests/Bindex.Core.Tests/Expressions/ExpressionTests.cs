using Bindex.Core.Expressions;

namespace Bindex.Core.Tests.Expressions;

public class ExpressionTests
{
    private static readonly Dictionary<string, object?> Row = new()
    {
        ["Name"] = "NTG-01-CAM-001",
        ["MacAddr"] = "00-16-3E-AB-CD-EF",
        ["Email"] = "  Ava.Shah@Example.CO.UK ",
        ["IsActive"] = true,
        ["Count"] = 3,
        ["Empty"] = "  ",
        ["Missing"] = null,
        ["Deployed"] = new DateTime(2026, 1, 5),
        ["Odd Name"] = "spaced",
        ["Login"] = "corp\\ashah",
    };

    [Theory]
    [InlineData("Name", "NTG-01-CAM-001")]
    [InlineData("name", "NTG-01-CAM-001")]
    [InlineData("'literal'", "literal")]
    [InlineData("'it''s'", "it's")]
    [InlineData("norm_mac(MacAddr)", "00163eabcdef")]
    [InlineData("norm_email(Email)", "ava.shah@example.co.uk")]
    [InlineData("norm_login(Login)", "CORP\\ASHAH")]
    [InlineData("upper(trim(Name))", "NTG-01-CAM-001")]
    [InlineData("concat('site:', substring(Name, 0, 6))", "site:NTG-01")]
    [InlineData("split_part(Name, '-', 3)", "CAM")]
    [InlineData("IsActive ? 'active' : 'retired'", "active")]
    [InlineData("Count > 2 ? 'many' : 'few'", "many")]
    [InlineData("Missing ?? 'fallback'", "fallback")]
    [InlineData("coalesce(Missing, Empty, 'third')", "third")]
    [InlineData("Name + '/' + Count", "NTG-01-CAM-001/3")]
    [InlineData("norm_date(Deployed)", "2026-01-05")]
    [InlineData("[Odd Name]", "spaced")]
    [InlineData("digits(MacAddr)", "00163")]
    [InlineData("replace(Name, '-', '')", "NTG01CAM001")]
    [InlineData("to_text(Count == 3)", "true")]
    [InlineData("to_text(Count == '3')", "true")]
    [InlineData("to_text(!IsActive || contains(Name, 'cam'))", "true")]
    [InlineData("to_text(starts_with(Name, 'ntg') && ends_with(Name, '001'))", "true")]
    [InlineData("to_text(Name != 'x' && is_empty(Empty) && is_null(Missing))", "true")]
    public void Evaluates(string text, string expected)
    {
        Assert.Equal(expected, Expression.Parse(text).EvaluateText(Row));
    }

    [Theory]
    [InlineData("concat(Name, Missing)")]
    [InlineData("lower(Missing)")]
    [InlineData("norm_mac('not a mac')")]
    [InlineData("norm_email('nobody')")]
    [InlineData("Missing + 'x'")]
    [InlineData("split_part(Name, '-', 9)")]
    public void NullPropagates(string text)
    {
        Assert.Null(Expression.Parse(text).Evaluate(Row));
    }

    [Fact]
    public void ReportsColumnsRead()
    {
        var expression = Expression.Parse("concat(ModelName, '@', ModelVer) ?? [Odd Name]");

        Assert.Equal(["ModelName", "ModelVer", "Odd Name"], expression.Columns.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("", "empty")]
    [InlineData("lower(", "end of expression")]
    [InlineData("'open", "Unterminated string")]
    [InlineData("Name Name", "Unexpected")]
    [InlineData("a ? b", "Expected ':'")]
    [InlineData("exec('rm -rf')", "Unknown function 'exec'")]
    [InlineData("System.IO.File(x)", "Unexpected '.'")]
    [InlineData("lower(a, b)", "takes 1 argument")]
    public void RejectsInvalidExpressions(string text, string expectedMessagePart)
    {
        var error = Assert.Throws<ExpressionException>(() => Expression.Parse(text));

        Assert.Contains(expectedMessagePart, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LimitsNestingDepth()
    {
        var deep = new string('(', 40) + "1" + new string(')', 40);

        var error = Assert.Throws<ExpressionException>(() => Expression.Parse(deep));
        Assert.Contains("nested", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LimitsLength()
    {
        Assert.Throws<ExpressionException>(() => Expression.Parse(new string('a', Expression.MaxLength + 1)));
    }

    [Fact]
    public void ComparingNullWithLessThanIsAnError()
    {
        Assert.Throws<ExpressionException>(() => Expression.Parse("Missing < 3").Evaluate(Row));
    }

    [Theory]
    [InlineData("00:16:3E:AB:CD:EF", "00163eabcdef")]
    [InlineData("0016.3eab.cdef", "00163eabcdef")]
    [InlineData("00163EABCDEF", "00163eabcdef")]
    [InlineData("00:16:3E:AB:CD", null)]
    [InlineData("zz:16:3E:AB:CD:EF", null)]
    public void NormalisesMacAddresses(string input, string? expected)
    {
        Assert.Equal(expected, Normalize.Mac(input));
    }
}
