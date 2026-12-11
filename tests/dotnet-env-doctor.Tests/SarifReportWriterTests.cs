using System.Text.Json;

namespace DotnetEnvDoctor.Tests;

public sealed class SarifReportWriterTests
{
    // Fake fixtures. They are only used to prove that values never leak into SARIF output.
    private const string SentinelApiKey = "Sk-Sentinel-Committed-41a9";
    private const string SentinelConnection = "Server=sentinel-host;Password=Sentinel-Pw-93Kd";
    private const string SentinelBool = "sentinel-not-a-bool";
    private const string SentinelVendorToken = "ghp_aB3dE5fG7hJ9kL1mN2pQ4rS6tU8vW0";
    private const string SentinelPlaceholder = "CHANGEME";

    [Fact]
    public void Write_ValidationResult_EmitsSarifVersionSchemaAndSingleRun()
    {
        using var doc = JsonDocument.Parse(SarifReportWriter.Write(new ValidationResult(Array.Empty<Finding>()), indented: false));
        var root = doc.RootElement;

        Assert.Equal("2.1.0", root.GetProperty("version").GetString());
        Assert.EndsWith("sarif-2.1.0.json", root.GetProperty("$schema").GetString(), StringComparison.Ordinal);
        Assert.Single(root.GetProperty("runs").EnumerateArray());
        Assert.Equal("dotnet-env-doctor", Driver(root).GetProperty("name").GetString());
    }

    [Fact]
    public void Write_ValidationResult_DeclaresRulesED001ToED005()
    {
        using var doc = JsonDocument.Parse(SarifReportWriter.Write(new ValidationResult(Array.Empty<Finding>())));

        Assert.Equal(
            new[] { "ED001", "ED002", "ED003", "ED004", "ED005" },
            RuleIds(doc.RootElement));
    }

    [Fact]
    public void Write_ValidationResult_MapsSeverityToLevelAndCodeToRuleId()
    {
        var result = new ValidationResult(new[]
        {
            new Finding("Api:Key", Severity.Error, FindingCodes.MissingRequired, "Required key is missing or empty", "appsettings.json"),
            new Finding("Logging:Level", Severity.Warning, FindingCodes.UndeclaredKey, "Key is not declared in the schema", "appsettings.json"),
            new Finding("Api:Note", Severity.Info, FindingCodes.UndeclaredKey, "Key is not declared in the schema", "appsettings.json"),
        });

        using var doc = JsonDocument.Parse(SarifReportWriter.Write(result, indented: false));
        var results = Results(doc.RootElement).ToList();

        Assert.Equal(3, results.Count);
        Assert.Equal(FindingCodes.MissingRequired, results[0].GetProperty("ruleId").GetString());
        Assert.Equal("error", results[0].GetProperty("level").GetString());
        Assert.Equal("warning", results[1].GetProperty("level").GetString());
        Assert.Equal("note", results[2].GetProperty("level").GetString());
    }

    [Fact]
    public void Write_Finding_UsesMessageAsResultText()
    {
        var result = new ValidationResult(new[]
        {
            new Finding("Api:Key", Severity.Error, FindingCodes.MissingRequired, "Required key is missing or empty", "appsettings.json"),
        });

        using var doc = JsonDocument.Parse(SarifReportWriter.Write(result));
        var first = Results(doc.RootElement).Single();

        Assert.Equal("Required key is missing or empty", first.GetProperty("message").GetProperty("text").GetString());
    }

    [Fact]
    public void Write_FileNameSource_SetsArtifactLocationUri()
    {
        var result = new ValidationResult(new[]
        {
            new Finding("Api:Key", Severity.Error, FindingCodes.MissingRequired, "Required key is missing or empty", "appsettings.Production.json"),
        });

        using var doc = JsonDocument.Parse(SarifReportWriter.Write(result));
        var location = Results(doc.RootElement).Single()
            .GetProperty("locations").EnumerateArray().Single()
            .GetProperty("physicalLocation").GetProperty("artifactLocation");

        Assert.Equal("appsettings.Production.json", location.GetProperty("uri").GetString());
    }

    [Theory]
    [InlineData("environment")]
    [InlineData("environment (ConnectionStrings*)")]
    [InlineData(null)]
    public void Write_SourceNotAFileName_OmitsLocations(string? source)
    {
        var result = new ValidationResult(new[]
        {
            new Finding("Api:Key", Severity.Error, FindingCodes.MissingRequired, "Required key is missing or empty", source),
        });

        using var doc = JsonDocument.Parse(SarifReportWriter.Write(result));
        var first = Results(doc.RootElement).Single();

        Assert.False(first.TryGetProperty("locations", out _));
    }

    [Fact]
    public void Write_SecretIssues_DeclaresRulesED101ToED104()
    {
        using var doc = JsonDocument.Parse(SarifReportWriter.Write(Array.Empty<SecretIssue>()));

        Assert.Equal(
            new[] { "ED101", "ED102", "ED103", "ED104" },
            RuleIds(doc.RootElement));
    }

    [Fact]
    public void Write_SecretIssues_MapsKindToRuleIdAndLevel()
    {
        IReadOnlyList<SecretIssue> issues = new[]
        {
            new SecretIssue("Db:Password", SecretIssueKind.MissingSecret, null, "Secret is not set in any source"),
            new SecretIssue("Api:Key", SecretIssueKind.SecretInCommittedFile, "appsettings.json", "Secret has a real value in committed file 'appsettings.json'"),
            new SecretIssue("Vendor:Token", SecretIssueKind.UndeclaredSecretLike, "environment", "Value looks like a credential but the key is not declared as a secret"),
            new SecretIssue("Mail:Password", SecretIssueKind.PlaceholderValue, "environment", "Secret holds a placeholder value in source 'environment'"),
        };

        using var doc = JsonDocument.Parse(SarifReportWriter.Write(issues, indented: false));
        var results = Results(doc.RootElement).ToList();

        Assert.Equal(new[] { "ED101", "ED102", "ED103", "ED104" }, results.Select(r => r.GetProperty("ruleId").GetString()));
        Assert.Equal(new[] { "error", "error", "warning", "error" }, results.Select(r => r.GetProperty("level").GetString()));
        Assert.False(results[0].TryGetProperty("locations", out _));
        Assert.Equal(
            "appsettings.json",
            results[1].GetProperty("locations")[0].GetProperty("physicalLocation").GetProperty("artifactLocation").GetProperty("uri").GetString());
    }

    [Fact]
    public void Write_SecretIssuesAndValidationFromSnapshots_NeverContainSnapshotValues()
    {
        var schema = new ConfigSchema(new[]
        {
            new ConfigKeySpec("ConnectionStrings:Default", ConfigValueKind.ConnectionString),
            new ConfigKeySpec("Api:Key", ConfigValueKind.Secret),
            new ConfigKeySpec("Mail:Password", ConfigValueKind.Secret),
            new ConfigKeySpec("Feature:Enabled", ConfigValueKind.Boolean),
        });

        var appSettings = Snapshot("appsettings.json",
            ("Api:Key", SentinelApiKey),
            ("ConnectionStrings:Default", SentinelConnection),
            ("Feature:Enabled", SentinelBool));
        var environment = Snapshot("environment",
            ("Mail:Password", SentinelPlaceholder),
            ("Vendor:Token", SentinelVendorToken));

        var validation = new ConfigValidator().Validate(schema, appSettings);
        var issues = new SecretDetector().Scan(schema, new[] { appSettings, environment });

        Assert.NotEmpty(validation.Findings);
        Assert.NotEmpty(issues);

        var output = SarifReportWriter.Write(validation) + SarifReportWriter.Write(issues);

        foreach (var value in appSettings.Values.Values.Concat(environment.Values.Values))
        {
            Assert.DoesNotContain(value!, output, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Write_IndentedFlagFalse_ProducesSingleLine()
    {
        var json = SarifReportWriter.Write(new ValidationResult(Array.Empty<Finding>()), indented: false);

        Assert.DoesNotContain('\n', json);
    }

    [Fact]
    public void Write_NullValidationResult_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => SarifReportWriter.Write((ValidationResult)null!));
    }

    [Fact]
    public void Write_NullSecretIssues_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => SarifReportWriter.Write((IReadOnlyList<SecretIssue>)null!));
    }

    private static ConfigSnapshot Snapshot(string name, params (string Key, string? Value)[] values)
    {
        return new ConfigSnapshot(name, values.ToDictionary(v => v.Key, v => v.Value, StringComparer.OrdinalIgnoreCase));
    }

    private static JsonElement Driver(JsonElement root)
    {
        return root.GetProperty("runs")[0].GetProperty("tool").GetProperty("driver");
    }

    private static IEnumerable<JsonElement> Results(JsonElement root)
    {
        return root.GetProperty("runs")[0].GetProperty("results").EnumerateArray();
    }

    private static List<string?> RuleIds(JsonElement root)
    {
        return Driver(root).GetProperty("rules").EnumerateArray()
            .Select(r => r.GetProperty("id").GetString())
            .ToList();
    }
}
