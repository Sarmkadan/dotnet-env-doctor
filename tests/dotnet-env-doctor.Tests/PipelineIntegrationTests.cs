using System.Collections;

namespace DotnetEnvDoctor.Tests;

public sealed class PipelineIntegrationTests : IDisposable
{
    private const string FileSecret = "s3cr3t-Value-42";
    private const string EnvironmentSecret = "env-s3cr3t-Value-99";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "envdoctor-pipeline-" + Guid.NewGuid().ToString("N"));

    public PipelineIntegrationTests()
    {
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public async Task ValidateAsync_DotEnvOverridesJsonInteger_ReportsKindMismatchFromDotEnv()
    {
        var schemaPath = WriteFile("schema.json", """
            { "keys": [
                { "key": "Smtp:Port", "kind": "Integer", "required": true }
            ] }
            """);
        var sources = new IConfigSource[]
        {
            new JsonFileConfigSource(WriteFile("appsettings.json", """{ "Smtp": { "Port": 587 } }""")),
            new DotEnvFileConfigSource(WriteFile(".env", "Smtp__Port=abc")),
        };

        var result = await new EnvDoctorRunner().ValidateAsync(schemaPath, sources);

        var finding = Assert.Single(result.Findings);
        Assert.Equal("Smtp:Port", finding.Key);
        Assert.Equal(FindingCodes.KindMismatch, finding.Code);
        Assert.Equal(".env", finding.Source);
        Assert.False(result.IsValid);
    }

    [Fact]
    public async Task ValidateAsync_NullInLaterJsonFile_OverridesEarlierValueAndReportsMissingRequired()
    {
        var schemaPath = WriteFile("schema.json", """
            { "keys": [
                { "key": "Api:Key", "kind": "Secret", "required": true }
            ] }
            """);
        var sources = new IConfigSource[]
        {
            new JsonFileConfigSource(WriteFile("appsettings.json", $$"""{ "Api": { "Key": "{{FileSecret}}" } }""")),
            new JsonFileConfigSource(WriteFile("appsettings.Production.json", """{ "Api": { "Key": null } }""")),
        };

        var result = await new EnvDoctorRunner().ValidateAsync(schemaPath, sources);

        var finding = Assert.Single(result.Findings);
        Assert.Equal("Api:Key", finding.Key);
        Assert.Equal(FindingCodes.MissingRequired, finding.Code);
        Assert.False(result.IsValid);
        Assert.DoesNotContain(FileSecret, JsonReportWriter.Write(result), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ValidateAsync_PrefixedEnvironmentVariable_SatisfiesRequiredConnectionString()
    {
        var schemaPath = WriteFile("schema.json", """
            { "keys": [
                { "key": "ConnectionStrings:Default", "kind": "ConnectionString", "required": true }
            ] }
            """);
        var table = new Hashtable { ["MYAPP_ConnectionStrings__Default"] = "Server=db;Database=app" };
        var sources = new IConfigSource[]
        {
            new JsonFileConfigSource(WriteFile("appsettings.json", """{ "ConnectionStrings": { "Default": "" } }""")),
            new EnvironmentConfigSource("MYAPP_", () => table),
        };

        var result = await new EnvDoctorRunner().ValidateAsync(schemaPath, sources);

        Assert.True(result.IsValid);
        Assert.Empty(result.Findings);
    }

    [Fact]
    public async Task ValidateAsync_UnprefixedEnvironment_ReportsUndeclaredKeysAsWarnings()
    {
        // Documents current behaviour: without a prefix every process variable is a candidate key,
        // so each one that is not declared in the schema produces an ED004 warning.
        var schemaPath = WriteFile("schema.json", """
            { "keys": [
                { "key": "ConnectionStrings:Default", "kind": "ConnectionString", "required": true }
            ] }
            """);
        var table = new Hashtable
        {
            ["ConnectionStrings__Default"] = "Server=db;Database=app",
            ["PATH"] = "/usr/bin",
            ["HOME"] = "/root",
            ["LANG"] = "C.UTF-8",
        };
        var sources = new IConfigSource[]
        {
            new EnvironmentConfigSource(null, () => table),
        };

        var result = await new EnvDoctorRunner().ValidateAsync(
            schemaPath,
            sources,
            new ValidationOptions { ReportUndeclaredKeys = true });

        var undeclared = result.Findings.Where(f => f.Code == FindingCodes.UndeclaredKey).ToList();
        Assert.Equal(3, undeclared.Count);
        Assert.All(undeclared, f => Assert.Equal(Severity.Warning, f.Severity));
        Assert.All(undeclared, f => Assert.Equal("environment", f.Source));
        Assert.Equal(new[] { "HOME", "LANG", "PATH" }, undeclared.Select(f => f.Key).Order(StringComparer.Ordinal));
        Assert.True(result.IsValid);
    }

    [Fact]
    public async Task ScanSecretsAsync_EnvironmentOverridesCommittedSecret_ReportsSecretInCommittedFile()
    {
        var schemaPath = WriteFile("schema.json", """
            { "keys": [
                { "key": "Api:Key", "kind": "Secret", "required": true }
            ] }
            """);
        var table = new Hashtable { ["Api__Key"] = EnvironmentSecret };
        var sources = new IConfigSource[]
        {
            new JsonFileConfigSource(WriteFile("appsettings.json", $$"""{ "Api": { "Key": "{{FileSecret}}" } }""")),
            new EnvironmentConfigSource(null, () => table),
        };

        var runner = new EnvDoctorRunner();
        var validation = await runner.ValidateAsync(schemaPath, sources);
        var issues = await runner.ScanSecretsAsync(schemaPath, sources);

        Assert.True(validation.IsValid);
        var issue = Assert.Single(issues.Where(i => i.Kind == SecretIssueKind.SecretInCommittedFile));
        Assert.Equal("Api:Key", issue.Key);
        Assert.Equal("appsettings.json", issue.Source);
        Assert.DoesNotContain(issues, i => i.Kind == SecretIssueKind.MissingSecret);

        var json = JsonReportWriter.Write(issues);
        Assert.DoesNotContain(FileSecret, json, StringComparison.Ordinal);
        Assert.DoesNotContain(EnvironmentSecret, json, StringComparison.Ordinal);
        Assert.DoesNotContain(FileSecret, JsonReportWriter.Write(validation), StringComparison.Ordinal);
        Assert.DoesNotContain(EnvironmentSecret, JsonReportWriter.Write(validation), StringComparison.Ordinal);
    }

    private string WriteFile(string name, string content)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, content);
        return path;
    }
}
