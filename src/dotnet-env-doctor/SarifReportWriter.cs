using System.Text.Json;
using System.Text.Json.Serialization;

namespace DotnetEnvDoctor;

/// <summary>
/// Serialises validation and secret-detection results as a SARIF 2.1.0 log, so CI systems that read SARIF
/// (for example GitHub code scanning) can show each finding as an annotation.
/// Each finding becomes one result whose <c>ruleId</c> is its stable code. Messages are the fixed texts from
/// the validator and the secret detector, so no configuration value is ever written. A location is set only
/// when the source name looks like a file name; otherwise the result has no location.
/// </summary>
public static class SarifReportWriter
{
    private const string SarifSchema = "https://json.schemastore.org/sarif-2.1.0.json";
    private const string SarifVersion = "2.1.0";
    private const string ToolName = "dotnet-env-doctor";

    // Characters that rule out a source name as a relative file reference: path separators, URI delimiters and spaces.
    private static readonly char[] NonFileNameChars = Path.GetInvalidFileNameChars()
        .Concat(" *()?#%:".ToCharArray())
        .ToArray();

    private static readonly IReadOnlyList<RuleDto> ValidationRules =
    [
        Rule(FindingCodes.MissingRequired, "Required key is missing or empty", LevelOf(Severity.Error)),
        Rule(FindingCodes.KindMismatch, "Value does not match the declared kind", LevelOf(Severity.Error)),
        Rule(FindingCodes.PatternMismatch, "Value does not match the declared pattern", LevelOf(Severity.Error)),
        Rule(FindingCodes.UndeclaredKey, "Key is not declared in the schema", LevelOf(Severity.Warning)),
        Rule(FindingCodes.InvalidPattern, "Declared pattern cannot be compiled or timed out", LevelOf(Severity.Error)),
    ];

    private static readonly IReadOnlyList<RuleDto> SecretRules =
    [
        Rule(FindingCodes.MissingSecret, "Secret is not set in any source", LevelOf(SecretIssueKind.MissingSecret)),
        Rule(FindingCodes.SecretInCommittedFile, "Secret has a real value in a committed file", LevelOf(SecretIssueKind.SecretInCommittedFile)),
        Rule(FindingCodes.UndeclaredSecretLike, "Value looks like a credential but its key is not declared as a secret", LevelOf(SecretIssueKind.UndeclaredSecretLike)),
        Rule(FindingCodes.PlaceholderValue, "Secret still holds a placeholder value", LevelOf(SecretIssueKind.PlaceholderValue)),
    ];

    private static readonly JsonSerializerOptions IndentedOptions = CreateOptions(indented: true);
    private static readonly JsonSerializerOptions CompactOptions = CreateOptions(indented: false);

    /// <summary>
    /// Serialises a validation result to a SARIF 2.1.0 log.
    /// </summary>
    /// <param name="result">Validation result to serialise.</param>
    /// <param name="indented">Whether to format the output with indentation. Default: <c>true</c>.</param>
    /// <returns>
    /// A SARIF log with one run. Its rules are <c>ED001</c> to <c>ED005</c>. <see cref="Severity.Error"/> maps to
    /// <c>error</c>, <see cref="Severity.Warning"/> to <c>warning</c> and <see cref="Severity.Info"/> to <c>note</c>.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="result"/> is <c>null</c>.</exception>
    public static string Write(ValidationResult result, bool indented = true)
    {
        ArgumentNullException.ThrowIfNull(result);

        var results = result.Findings
            .Select(f => new ResultDto(f.Code, LevelOf(f.Severity), new TextDto(f.Message), LocationsFor(f.Source)))
            .ToList();

        return Serialize(CreateLog(ValidationRules, results), indented);
    }

    /// <summary>
    /// Serialises secret-detection issues to a SARIF 2.1.0 log.
    /// </summary>
    /// <param name="issues">Issues to serialise. Values are never included in the output.</param>
    /// <param name="indented">Whether to format the output with indentation. Default: <c>true</c>.</param>
    /// <returns>
    /// A SARIF log with one run. Its rules are <c>ED101</c> to <c>ED104</c>, one per <see cref="SecretIssueKind"/>.
    /// <see cref="SecretIssueKind.UndeclaredSecretLike"/> maps to <c>warning</c>, and every other kind to <c>error</c>.
    /// This matches the exit codes of <see cref="EnvDoctorRunner.ToExitCode(IReadOnlyList{SecretIssue})"/>.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="issues"/> is <c>null</c>.</exception>
    public static string Write(IReadOnlyList<SecretIssue> issues, bool indented = true)
    {
        ArgumentNullException.ThrowIfNull(issues);

        var results = issues
            .Select(i => new ResultDto(RuleIdOf(i.Kind), LevelOf(i.Kind), new TextDto(i.Message), LocationsFor(i.Source)))
            .ToList();

        return Serialize(CreateLog(SecretRules, results), indented);
    }

    private static SarifLogDto CreateLog(IReadOnlyList<RuleDto> rules, IReadOnlyList<ResultDto> results)
    {
        var driver = new DriverDto(ToolName, rules);
        var run = new RunDto(new ToolDto(driver), results);
        return new SarifLogDto(SarifSchema, SarifVersion, new[] { run });
    }

    private static RuleDto Rule(string id, string description, string level) =>
        new(id, new TextDto(description), new ConfigurationDto(level));

    private static string RuleIdOf(SecretIssueKind kind) => kind switch
    {
        SecretIssueKind.MissingSecret => FindingCodes.MissingSecret,
        SecretIssueKind.SecretInCommittedFile => FindingCodes.SecretInCommittedFile,
        SecretIssueKind.UndeclaredSecretLike => FindingCodes.UndeclaredSecretLike,
        SecretIssueKind.PlaceholderValue => FindingCodes.PlaceholderValue,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown secret issue kind."),
    };

    private static string LevelOf(Severity severity) => severity switch
    {
        Severity.Error => "error",
        Severity.Warning => "warning",
        Severity.Info => "note",
        _ => throw new ArgumentOutOfRangeException(nameof(severity), severity, "Unknown severity."),
    };

    private static string LevelOf(SecretIssueKind kind) =>
        kind == SecretIssueKind.UndeclaredSecretLike ? "warning" : "error";

    private static IReadOnlyList<LocationDto>? LocationsFor(string? source)
    {
        if (!LooksLikeFileName(source))
        {
            return null;
        }

        return new[] { new LocationDto(new PhysicalLocationDto(new ArtifactLocationDto(source!))) };
    }

    private static bool LooksLikeFileName(string? source)
    {
        return !string.IsNullOrWhiteSpace(source)
            && source.Contains('.', StringComparison.Ordinal)
            && source.IndexOfAny(NonFileNameChars) < 0;
    }

    private static string Serialize<T>(T log, bool indented)
    {
        return JsonSerializer.Serialize(log, indented ? IndentedOptions : CompactOptions);
    }

    private static JsonSerializerOptions CreateOptions(bool indented)
    {
        return new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = indented,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };
    }

    private sealed record SarifLogDto(
        [property: JsonPropertyName("$schema")] string Schema,
        string Version,
        IReadOnlyList<RunDto> Runs);

    private sealed record RunDto(
        ToolDto Tool,
        IReadOnlyList<ResultDto> Results);

    private sealed record ToolDto(DriverDto Driver);

    private sealed record DriverDto(
        string Name,
        IReadOnlyList<RuleDto> Rules);

    private sealed record RuleDto(
        string Id,
        TextDto ShortDescription,
        ConfigurationDto DefaultConfiguration);

    private sealed record ConfigurationDto(string Level);

    private sealed record ResultDto(
        string RuleId,
        string Level,
        TextDto Message,
        IReadOnlyList<LocationDto>? Locations);

    private sealed record TextDto(string Text);

    private sealed record LocationDto(PhysicalLocationDto PhysicalLocation);

    private sealed record PhysicalLocationDto(ArtifactLocationDto ArtifactLocation);

    private sealed record ArtifactLocationDto(string Uri);
}
