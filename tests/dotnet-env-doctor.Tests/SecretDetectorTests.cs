namespace DotnetEnvDoctor.Tests;

public sealed class SecretDetectorTests
{
    private const string AppSettings = "appsettings.json";
    private const string Production = "appsettings.Production.json";
    private const string EnvironmentSource = "environment";

    // Fake fixtures. They are only used to prove that values never leak into issue messages.
    private const string RealApiKey = "Qz7pLm2Vx9RtBn4Wc8Yd";
    private const string RealSmtpPassword = "Mx4vKe9Qa2Lp7Zr";
    private const string RealConnection = "Server=db.internal;Database=app;User Id=svc;Password=Pq8rTz2Wm5Lk";
    private const string HighEntropyLogLevel = "q8Zt3LxV7mNcR1pWbK9sYd2HfGjE4uAo";
    private const string GhToken = "ghp_aB3dE5fG7hJ9kL1mN2pQ4rS6tU8vW0";

    private static readonly IConfigSchema Schema = new ConfigSchema(new[]
    {
        new ConfigKeySpec("ConnectionStrings:Default", ConfigValueKind.ConnectionString),
        new ConfigKeySpec("Api:Key", ConfigValueKind.Secret),
        new ConfigKeySpec("Smtp:Password", ConfigValueKind.Secret),
        new ConfigKeySpec("Logging:LogLevel:Default", ConfigValueKind.String),
    });

    [Fact]
    public void Scan_SecretAbsentEverywhere_MissingSecret()
    {
        var issues = Scan(
            Snapshot(AppSettings, ("Logging:LogLevel:Default", "Information")),
            Snapshot(Production),
            Snapshot(EnvironmentSource, ("ConnectionStrings:Default", RealConnection), ("Smtp:Password", RealSmtpPassword)));

        var issue = Assert.Single(issues, i => i.Key == "Api:Key");
        Assert.Equal(SecretIssueKind.MissingSecret, issue.Kind);
        Assert.Null(issue.Source);
    }

    [Fact]
    public void Scan_SecretEmptyInAllSources_MissingSecret()
    {
        var issues = Scan(
            Snapshot(AppSettings, ("Api:Key", string.Empty), ("Logging:LogLevel:Default", "Information")),
            Snapshot(Production, ("Api:Key", "   ")),
            Snapshot(EnvironmentSource, ("Api:Key", string.Empty), ("ConnectionStrings:Default", RealConnection), ("Smtp:Password", RealSmtpPassword)));

        var issue = Assert.Single(issues, i => i.Key == "Api:Key");
        Assert.Equal(SecretIssueKind.MissingSecret, issue.Kind);
    }

    [Fact]
    public void Scan_SecretOnlyInEnvironment_NoIssue()
    {
        var issues = Scan(Healthy());

        Assert.Empty(issues);
    }

    [Fact]
    public void Scan_SecretIsCHANGEME_PlaceholderValue()
    {
        var issues = Scan(
            Snapshot(AppSettings, ("Api:Key", "CHANGEME"), ("Logging:LogLevel:Default", "Information")),
            Snapshot(Production),
            Snapshot(EnvironmentSource, ("ConnectionStrings:Default", RealConnection), ("Smtp:Password", RealSmtpPassword)));

        var issue = Assert.Single(issues, i => i.Key == "Api:Key");
        Assert.Equal(SecretIssueKind.PlaceholderValue, issue.Kind);
        Assert.Equal(AppSettings, issue.Source);
    }

    [Fact]
    public void Scan_SecretIsAngleBracketTemplate_PlaceholderValue()
    {
        var issues = Scan(
            Snapshot(AppSettings, ("Api:Key", "<your-api-key>"), ("Logging:LogLevel:Default", "Information")),
            Snapshot(Production),
            Snapshot(EnvironmentSource, ("ConnectionStrings:Default", RealConnection), ("Smtp:Password", RealSmtpPassword)));

        var issue = Assert.Single(issues, i => i.Key == "Api:Key");
        Assert.Equal(SecretIssueKind.PlaceholderValue, issue.Kind);
        Assert.Equal(AppSettings, issue.Source);
    }

    [Fact]
    public void Scan_PlaceholderInJsonOverriddenByEnvironment_NoPlaceholderIssue()
    {
        // The placeholder in appsettings.json is skipped by the committed-file check, and the
        // environment value wins the merge, so nothing should be reported.
        var issues = Scan(
            Snapshot(AppSettings, ("Api:Key", "CHANGEME"), ("Logging:LogLevel:Default", "Information")),
            Snapshot(Production),
            Snapshot(EnvironmentSource, ("ConnectionStrings:Default", RealConnection), ("Api:Key", RealApiKey), ("Smtp:Password", RealSmtpPassword)));

        Assert.DoesNotContain(issues, i => i.Kind == SecretIssueKind.PlaceholderValue);
        Assert.Empty(issues);
    }

    [Fact]
    public void Scan_RealSecretInAppsettingsJson_SecretInCommittedFile()
    {
        var issues = Scan(
            Snapshot(AppSettings, ("Api:Key", RealApiKey), ("Logging:LogLevel:Default", "Information")),
            Snapshot(Production),
            Snapshot(EnvironmentSource, ("ConnectionStrings:Default", RealConnection), ("Smtp:Password", RealSmtpPassword)));

        var issue = Assert.Single(issues, i => i.Key == "Api:Key");
        Assert.Equal(SecretIssueKind.SecretInCommittedFile, issue.Kind);
        Assert.Equal(AppSettings, issue.Source);
    }

    [Fact]
    public void Scan_RealSecretInEnvironment_NotReportedAsCommitted()
    {
        var issues = Scan(Healthy());

        Assert.DoesNotContain(issues, i => i.Kind == SecretIssueKind.SecretInCommittedFile);
    }

    [Fact]
    public void Scan_HighEntropyValueOnStringKey_UndeclaredSecretLike()
    {
        var issues = Scan(Healthy(environmentLogLevel: HighEntropyLogLevel));

        var issue = Assert.Single(issues, i => i.Key == "Logging:LogLevel:Default");
        Assert.Equal(SecretIssueKind.UndeclaredSecretLike, issue.Kind);
        Assert.Equal(EnvironmentSource, issue.Source);
    }

    [Fact]
    public void Scan_UrlOnStringKey_NotSecretLike()
    {
        var issues = Scan(Healthy(environmentLogLevel: "https://logs.example.com/api/v1/ingest"));

        Assert.Empty(issues);
    }

    [Fact]
    public void Scan_KnownPrefixTokenOnStringKey_UndeclaredSecretLike()
    {
        // Low entropy on purpose: only the ghp_ prefix should trigger the finding.
        var issues = Scan(Healthy(environmentLogLevel: "ghp_abababababababababababababab"));

        var issue = Assert.Single(issues, i => i.Key == "Logging:LogLevel:Default");
        Assert.Equal(SecretIssueKind.UndeclaredSecretLike, issue.Kind);
        Assert.Equal(EnvironmentSource, issue.Source);
    }

    [Fact]
    public void Scan_UriWithPasswordOnStringKey_UndeclaredSecretLikeWithoutLeakingPassword()
    {
        const string uriPassword = "S3cr3tP4ss";
        var issues = Scan(Healthy(environmentLogLevel: $"postgres://admin:{uriPassword}@db.prod:5432/app"));

        var issue = Assert.Single(issues, i => i.Key == "Logging:LogLevel:Default");
        Assert.Equal(SecretIssueKind.UndeclaredSecretLike, issue.Kind);
        Assert.Equal(EnvironmentSource, issue.Source);
        Assert.DoesNotContain(uriPassword, issue.Message);
    }

    [Fact]
    public void Scan_UriWithOnlyUserOnStringKey_NoIssue()
    {
        var issues = Scan(Healthy(environmentLogLevel: "https://deploy-bot@github.com/acme/repo.git"));

        Assert.Empty(issues);
    }

    [Fact]
    public void Scan_UriWithPlaceholderPasswordOnStringKey_NoIssue()
    {
        var issues = Scan(Healthy(environmentLogLevel: "postgres://app:${DB_PASS}@db.prod:5432/app"));

        Assert.Empty(issues);
    }

    [Fact]
    public void Scan_LongTokenStartingWithSlashOnStringKey_UndeclaredSecretLike()
    {
        var issues = Scan(Healthy(environmentLogLevel: "/Qz7pLm2Vx9RtBn4Wc8Yd3Hf6Gj1KsEa0Tu5XoLq"));

        var issue = Assert.Single(issues, i => i.Key == "Logging:LogLevel:Default");
        Assert.Equal(SecretIssueKind.UndeclaredSecretLike, issue.Kind);
        Assert.Equal(EnvironmentSource, issue.Source);
    }

    [Fact]
    public void Scan_DetectUndeclaredDisabled_NoUndeclaredIssues()
    {
        var snapshots = Healthy(environmentLogLevel: HighEntropyLogLevel);

        // Control: the same input is flagged with default options.
        var defaults = new SecretDetector().Scan(Schema, snapshots);
        Assert.Contains(defaults, i => i.Kind == SecretIssueKind.UndeclaredSecretLike);

        var options = new SecretDetectorOptions { DetectUndeclaredSecretLike = false };
        var issues = new SecretDetector(options).Scan(Schema, snapshots);

        Assert.Empty(issues);
    }

    [Fact]
    public void Scan_Messages_NeverContainSecretValue()
    {
        var issues = Scan(
            Snapshot(AppSettings,
                ("Api:Key", RealApiKey),
                ("ConnectionStrings:Default", RealConnection),
                ("Logging:LogLevel:Default", "Information")),
            Snapshot(Production, ("Smtp:Password", "CHANGEME")),
            Snapshot(EnvironmentSource,
                ("Logging:LogLevel:Default", HighEntropyLogLevel),
                ("Github:Token", GhToken)));

        // Make sure the scan actually produced each kind, so the assertions below are not vacuous.
        Assert.Contains(issues, i => i.Kind == SecretIssueKind.SecretInCommittedFile);
        Assert.Contains(issues, i => i.Kind == SecretIssueKind.PlaceholderValue);
        Assert.Contains(issues, i => i.Kind == SecretIssueKind.UndeclaredSecretLike);

        string[] fixtures = [RealApiKey, RealConnection, HighEntropyLogLevel, GhToken, "CHANGEME"];
        Assert.All(issues, issue =>
        {
            foreach (var fixture in fixtures)
            {
                Assert.DoesNotContain(fixture, issue.Message);
            }
        });
    }

    [Fact]
    public void Scan_Results_OrderedByKindThenKey()
    {
        var issues = Scan(
            Snapshot(AppSettings,
                ("Api:Key", RealApiKey),
                ("ConnectionStrings:Default", RealConnection),
                ("Logging:LogLevel:Default", "Information")),
            Snapshot(Production),
            Snapshot(EnvironmentSource,
                ("Logging:LogLevel:Default", HighEntropyLogLevel),
                ("Github:Token", GhToken)));

        // Kind order follows the enum (MissingSecret, SecretInCommittedFile, UndeclaredSecretLike, PlaceholderValue),
        // and keys within a kind are sorted case-insensitively.
        var expected = new[]
        {
            (SecretIssueKind.MissingSecret, "Smtp:Password"),
            (SecretIssueKind.SecretInCommittedFile, "Api:Key"),
            (SecretIssueKind.SecretInCommittedFile, "ConnectionStrings:Default"),
            (SecretIssueKind.UndeclaredSecretLike, "Github:Token"),
            (SecretIssueKind.UndeclaredSecretLike, "Logging:LogLevel:Default"),
        };

        Assert.Equal(expected, issues.Select(i => (i.Kind, i.Key)));
    }

    [Fact]
    public void Scan_NullSnapshots_ThrowsArgumentNullException()
    {
        var ex = Assert.Throws<ArgumentNullException>(() => new SecretDetector().Scan(Schema, null!));

        Assert.Equal("snapshots", ex.ParamName);
    }

    [Theory]
    [InlineData("Api:Key")]
    [InlineData("ConnectionStrings:Default")]
    public void Scan_ConnectionStringAndSecretKinds_MissingSecretWhenAbsent(string key)
    {
        // Only the key under test is absent; the other declared secrets are supplied by the environment.
        (string Key, string? Value)[] supplied =
        [
            ("ConnectionStrings:Default", RealConnection),
            ("Api:Key", RealApiKey),
            ("Smtp:Password", RealSmtpPassword),
        ];

        var issues = Scan(
            Snapshot(AppSettings, ("Logging:LogLevel:Default", "Information")),
            Snapshot(Production),
            Snapshot(EnvironmentSource, supplied.Where(e => e.Key != key).ToArray()));

        var issue = Assert.Single(issues, i => i.Key == key);
        Assert.Equal(SecretIssueKind.MissingSecret, issue.Kind);
        Assert.Null(issue.Source);
    }

    [Theory]
    [InlineData("Api:Key", RealApiKey)]
    [InlineData("ConnectionStrings:Default", RealConnection)]
    public void Scan_ConnectionStringAndSecretKinds_SecretInCommittedFileWhenRealValueInJson(string key, string value)
    {
        var issues = Scan(
            Snapshot(AppSettings, (key, value), ("Logging:LogLevel:Default", "Information")),
            Snapshot(Production),
            Snapshot(EnvironmentSource, ("ConnectionStrings:Default", RealConnection), ("Api:Key", RealApiKey), ("Smtp:Password", RealSmtpPassword)));

        var issue = Assert.Single(issues, i => i.Key == key && i.Kind == SecretIssueKind.SecretInCommittedFile);
        Assert.Equal(AppSettings, issue.Source);
    }

    [Theory]
    [InlineData(".env.example", true)]
    [InlineData(".env", false)]
    [InlineData("environment", false)]
    public void Scan_SnapshotNameAgainstDefaultPatterns_CommittedOnlyForEnvExample(string name, bool committed)
    {
        var issues = Scan(
            Snapshot(AppSettings, ("Logging:LogLevel:Default", "Information")),
            Snapshot(Production),
            Snapshot(name, ("Api:Key", RealApiKey), ("ConnectionStrings:Default", RealConnection), ("Smtp:Password", RealSmtpPassword)));

        var flaggedSources = issues
            .Where(i => i.Kind == SecretIssueKind.SecretInCommittedFile)
            .Select(i => i.Source)
            .Distinct()
            .ToArray();

        Assert.Equal(committed ? new[] { name } : Array.Empty<string>(), flaggedSources);
    }

    [Fact]
    public void Scan_PlaceholdersInCommittedFiles_NoSecretInCommittedFile()
    {
        var issues = Scan(
            Snapshot(AppSettings, ("Api:Key", "<your-api-key>"), ("ConnectionStrings:Default", "CHANGEME"), ("Logging:LogLevel:Default", "Information")),
            Snapshot(Production, ("Smtp:Password", "xxx")));

        Assert.DoesNotContain(issues, i => i.Kind == SecretIssueKind.SecretInCommittedFile);
        Assert.Equal(3, issues.Count(i => i.Kind == SecretIssueKind.PlaceholderValue));
    }

    [Fact]
    public void Scan_CustomCommittedFilePatterns_ReplaceDefaults()
    {
        var options = new SecretDetectorOptions { CommittedFilePatterns = ["config.json"] };
        var snapshots = new[]
        {
            Snapshot(AppSettings, ("Api:Key", RealApiKey), ("Logging:LogLevel:Default", "Information")),
            Snapshot("config.json", ("Smtp:Password", RealSmtpPassword)),
            Snapshot(Production),
            Snapshot(EnvironmentSource, ("ConnectionStrings:Default", RealConnection)),
        };

        var issues = new SecretDetector(options).Scan(Schema, snapshots);

        // appsettings.json is no longer a committed file, so its real Api:Key is not flagged.
        var committed = issues.Where(i => i.Kind == SecretIssueKind.SecretInCommittedFile).ToArray();
        var issue = Assert.Single(committed);
        Assert.Equal("Smtp:Password", issue.Key);
        Assert.Equal("config.json", issue.Source);
    }

    [Fact]
    public void Scan_CustomPlaceholderValues_ReplaceDefaults()
    {
        var options = new SecretDetectorOptions { PlaceholderValues = ["MYSTERY"] };
        var snapshots = new[]
        {
            Snapshot(AppSettings, ("Api:Key", "CHANGEME"), ("Logging:LogLevel:Default", "Information")),
            Snapshot(Production),
            Snapshot(EnvironmentSource, ("ConnectionStrings:Default", RealConnection), ("Api:Key", "MYSTERY"), ("Smtp:Password", RealSmtpPassword)),
        };

        var issues = new SecretDetector(options).Scan(Schema, snapshots);

        // The custom list flags MYSTERY, which is the effective (environment) value.
        var placeholder = Assert.Single(issues, i => i.Kind == SecretIssueKind.PlaceholderValue);
        Assert.Equal("Api:Key", placeholder.Key);
        Assert.Equal(EnvironmentSource, placeholder.Source);

        // CHANGEME is no longer a placeholder, so the committed copy in appsettings.json counts as a real secret.
        var committed = Assert.Single(issues, i => i.Kind == SecretIssueKind.SecretInCommittedFile);
        Assert.Equal("Api:Key", committed.Key);
        Assert.Equal(AppSettings, committed.Source);
    }

    [Fact]
    public void Scan_SameKeyDifferentCaseInTwoCommittedFiles_OneIssuePerSource()
    {
        var issues = Scan(
            Snapshot(AppSettings, ("Smtp:Password", RealSmtpPassword), ("ConnectionStrings:Default", RealConnection), ("Logging:LogLevel:Default", "Information")),
            Snapshot(Production, ("SMTP:PASSWORD", RealSmtpPassword)),
            Snapshot(EnvironmentSource, ("Api:Key", RealApiKey)));

        var smtp = issues
            .Where(i => i.Kind == SecretIssueKind.SecretInCommittedFile && string.Equals(i.Key, "Smtp:Password", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        Assert.Equal(2, smtp.Length);
        Assert.Equal(2, smtp.Select(i => i.Source).Distinct().Count());
        Assert.Contains(smtp, i => i.Source == AppSettings && i.Key == "Smtp:Password");
        Assert.Contains(smtp, i => i.Source == Production && i.Key == "SMTP:PASSWORD");
        Assert.DoesNotContain(issues, i => i.Kind == SecretIssueKind.MissingSecret);
    }

    [Fact]
    public void Scan_NoSnapshots_MissingSecretForEachRequiredSecretOnly()
    {
        var issues = new SecretDetector().Scan(Schema, Array.Empty<ConfigSnapshot>());

        // Results are ordered by key, so the three declared secrets appear in this order.
        Assert.Equal(new[] { "Api:Key", "ConnectionStrings:Default", "Smtp:Password" }, issues.Select(i => i.Key));
        Assert.All(issues, i =>
        {
            Assert.Equal(SecretIssueKind.MissingSecret, i.Kind);
            Assert.Null(i.Source);
        });
    }

    [Fact]
    public void Scan_WhitespaceOnlySecret_MissingSecret()
    {
        var issues = Scan(
            Snapshot(AppSettings, ("Api:Key", "   "), ("Logging:LogLevel:Default", "Information")),
            Snapshot(Production),
            Snapshot(EnvironmentSource, ("ConnectionStrings:Default", RealConnection), ("Smtp:Password", RealSmtpPassword)));

        var issue = Assert.Single(issues);
        Assert.Equal("Api:Key", issue.Key);
        Assert.Equal(SecretIssueKind.MissingSecret, issue.Kind);
        Assert.Null(issue.Source);
    }

    private static IReadOnlyList<SecretIssue> Scan(params ConfigSnapshot[] snapshots) =>
        new SecretDetector().Scan(Schema, snapshots);

    private static ConfigSnapshot Snapshot(string name, params (string Key, string? Value)[] values)
    {
        var dictionary = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in values)
        {
            dictionary[key] = value;
        }

        return new ConfigSnapshot(name, dictionary);
    }

    /// <summary>
    /// A configuration where every declared secret is supplied by the environment and nothing is flagged.
    /// </summary>
    private static ConfigSnapshot[] Healthy(string? environmentLogLevel = null)
    {
        var environment = new List<(string Key, string? Value)>
        {
            ("ConnectionStrings:Default", RealConnection),
            ("Api:Key", RealApiKey),
            ("Smtp:Password", RealSmtpPassword),
        };

        if (environmentLogLevel is not null)
        {
            environment.Add(("Logging:LogLevel:Default", environmentLogLevel));
        }

        return
        [
            Snapshot(AppSettings, ("Logging:LogLevel:Default", "Information")),
            Snapshot(Production),
            Snapshot(EnvironmentSource, environment.ToArray()),
        ];
    }
}
