using System.Globalization;
using System.Text.RegularExpressions;

namespace DotnetEnvDoctor.Tests;

public sealed class RegexPatternRuleTests
{
    [Fact]
    public void Evaluate_NoPattern_ReturnsNull()
    {
        var spec = new ConfigKeySpec("Api:Key");

        Assert.Null(new RegexPatternRule().Evaluate(spec, "anything", "appsettings.json"));
    }

    [Fact]
    public void Evaluate_NullValue_ReturnsNull()
    {
        var spec = new ConfigKeySpec("Api:Key", Pattern: "^[a-z]+$");

        Assert.Null(new RegexPatternRule().Evaluate(spec, null, "appsettings.json"));
    }

    [Fact]
    public void Evaluate_MatchingValue_ReturnsNull()
    {
        var spec = new ConfigKeySpec("Region:Code", Pattern: "^[a-z]{2}-[a-z]+$");

        Assert.Null(new RegexPatternRule().Evaluate(spec, "eu-west", "appsettings.json"));
    }

    [Fact]
    public void Evaluate_MismatchedValue_ReturnsErrorED003WithoutValue()
    {
        var spec = new ConfigKeySpec("Region:Code", Pattern: "^[a-z]{2}-[a-z]+$");

        var finding = new RegexPatternRule().Evaluate(spec, "SECRET-VALUE-123", "appsettings.json");

        Assert.NotNull(finding);
        Assert.Equal("Region:Code", finding.Key);
        Assert.Equal(Severity.Error, finding.Severity);
        Assert.Equal(FindingCodes.PatternMismatch, finding.Code);
        Assert.Equal("Value does not match pattern '^[a-z]{2}-[a-z]+$'", finding.Message);
        Assert.DoesNotContain("SECRET-VALUE-123", finding.Message);
        Assert.Equal("appsettings.json", finding.Source);
    }

    [Fact]
    public void Evaluate_CalledTwiceWithSamePattern_ReusesCompiledRegex()
    {
        var rule = new RegexPatternRule();
        var spec = new ConfigKeySpec("Region:Code", Pattern: "^[a-z]+$");

        Assert.Null(rule.Evaluate(spec, "abc", null));
        Assert.NotNull(rule.Evaluate(spec, "ABC", null));
        Assert.Null(rule.Evaluate(spec, "xyz", null));
    }

    [Fact]
    public void Evaluate_InvalidPattern_ReturnsErrorED005WithoutThrowing()
    {
        var spec = new ConfigKeySpec("Api:Key", Pattern: "[unclosed");

        var finding = new RegexPatternRule().Evaluate(spec, "value", "appsettings.json");

        Assert.NotNull(finding);
        Assert.Equal(FindingCodes.InvalidPattern, finding.Code);
        Assert.Equal(Severity.Error, finding.Severity);
        Assert.Equal("Pattern is invalid or timed out", finding.Message);
        Assert.Equal("Api:Key", finding.Key);
    }

    [Fact]
    public void Evaluate_CatastrophicPatternExceedsTimeout_ReturnsErrorED005WithoutThrowing()
    {
        var rule = new RegexPatternRule(TimeSpan.FromMilliseconds(50));
        var spec = new ConfigKeySpec("Api:Key", Pattern: "^(a+)+$");

        var finding = rule.Evaluate(spec, new string('a', 60) + "!", null);

        Assert.NotNull(finding);
        Assert.Equal(FindingCodes.InvalidPattern, finding.Code);
        Assert.Equal("Pattern is invalid or timed out", finding.Message);
    }

    [Fact]
    public void Constructor_ZeroTimeout_ThrowsArgumentOutOfRangeException()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new RegexPatternRule(TimeSpan.Zero));
    }

    [Fact]
    public void Constructor_NegativeTimeout_ThrowsArgumentOutOfRangeException()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new RegexPatternRule(TimeSpan.FromMilliseconds(-2)));
    }

    [Fact]
    public void Constructor_InfiniteMatchTimeout_IsAccepted()
    {
        var rule = new RegexPatternRule(Regex.InfiniteMatchTimeout);
        var spec = new ConfigKeySpec("Api:Key", Pattern: "^[a-z]+$");

        Assert.Null(rule.Evaluate(spec, "abc", null));

        const string secret = "SECRET-123";
        var finding = rule.Evaluate(spec, secret, null);

        Assert.NotNull(finding);
        Assert.Equal(FindingCodes.PatternMismatch, finding.Code);
        Assert.DoesNotContain(secret, finding.Message);
    }

    [Fact]
    public void Evaluate_CatastrophicPatternWithTenMillisecondTimeout_ReturnsInvalidPatternWithoutValue()
    {
        var rule = new RegexPatternRule(TimeSpan.FromMilliseconds(10));
        var spec = new ConfigKeySpec("Api:Key", Pattern: "^(a+)+$");
        string value = new string('a', 28) + "!";

        var finding = rule.Evaluate(spec, value, "appsettings.json");

        Assert.NotNull(finding);
        Assert.Equal("Api:Key", finding.Key);
        Assert.Equal(Severity.Error, finding.Severity);
        Assert.Equal(FindingCodes.InvalidPattern, finding.Code);
        Assert.Equal("Pattern is invalid or timed out", finding.Message);
        Assert.Equal("appsettings.json", finding.Source);
        Assert.DoesNotContain(value, finding.Message);
    }

    [Fact]
    public void Evaluate_ManySpecsWithSamePatternInParallel_ReturnsConsistentResults()
    {
        var rule = new RegexPatternRule();
        const int count = 512;
        var results = new Finding?[count];

        Parallel.For(0, count, i =>
        {
            var spec = new ConfigKeySpec($"Region:Code{i}", Pattern: "^[a-z]{2}-[a-z]+$");
            string value = i % 2 == 0 ? "eu-west" : $"SECRET-{i}";
            results[i] = rule.Evaluate(spec, value, "appsettings.json");
        });

        for (int i = 0; i < count; i++)
        {
            if (i % 2 == 0)
            {
                Assert.Null(results[i]);
                continue;
            }

            Finding? finding = results[i];
            Assert.NotNull(finding);
            Assert.Equal($"Region:Code{i}", finding.Key);
            Assert.Equal(FindingCodes.PatternMismatch, finding.Code);
            Assert.Equal("Value does not match pattern '^[a-z]{2}-[a-z]+$'", finding.Message);
            Assert.DoesNotContain($"SECRET-{i}", finding.Message);
        }
    }

    [Fact]
    public void Evaluate_UnanchoredPattern_MatchesSubstring()
    {
        var rule = new RegexPatternRule();
        var spec = new ConfigKeySpec("Api:Key", Pattern: "[a-z]+");

        Assert.Null(rule.Evaluate(spec, "123-abc-456", null));

        const string value = "123-456";
        var finding = rule.Evaluate(spec, value, null);

        Assert.NotNull(finding);
        Assert.Equal(FindingCodes.PatternMismatch, finding.Code);
        Assert.DoesNotContain(value, finding.Message);
    }

    [Fact]
    public void Evaluate_CaseInsensitiveInlinePatternUnderTurkishCulture_UsesInvariantCasing()
    {
        CultureInfo original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("tr-TR");
            var rule = new RegexPatternRule();
            var spec = new ConfigKeySpec("Mode:Flag", Pattern: "(?i)^I$");

            Assert.Null(rule.Evaluate(spec, "i", null));
            Assert.Null(rule.Evaluate(spec, "I", null));

            // U+0131 (dotless i) is not the invariant case-insensitive equivalent of 'I'.
            const string dotlessI = "ı";
            var finding = rule.Evaluate(spec, dotlessI, null);

            Assert.NotNull(finding);
            Assert.Equal(FindingCodes.PatternMismatch, finding.Code);
            Assert.DoesNotContain(dotlessI, finding.Message);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }
}
