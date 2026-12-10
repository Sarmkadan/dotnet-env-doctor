using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace DotnetEnvDoctor.Tests;

public sealed class ServiceCollectionExtensionsTests : IDisposable
{
    private const string Schema = """
        { "keys": [
            { "key": "ConnectionStrings:Default", "kind": "String", "required": true },
            { "key": "Api:Code", "kind": "String", "required": true, "pattern": "^(a+)+$" }
        ] }
        """;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "envdoctor-di-" + Guid.NewGuid().ToString("N"));

    public ServiceCollectionExtensionsTests()
    {
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void AddEnvDoctor_ResolvesAllServices()
    {
        var services = new ServiceCollection();
        services.AddEnvDoctor();

        using var provider = services.BuildServiceProvider();

        Assert.IsType<JsonSchemaLoader>(provider.GetRequiredService<IConfigSchemaLoader>());
        Assert.IsType<ConfigValidator>(provider.GetRequiredService<IConfigValidator>());
        Assert.IsType<EnvironmentDiffer>(provider.GetRequiredService<IEnvironmentDiffer>());
        Assert.IsType<SecretDetector>(provider.GetRequiredService<ISecretDetector>());
        Assert.IsType<EnvDoctorRunner>(provider.GetRequiredService<EnvDoctorRunner>());
        Assert.Same(provider.GetRequiredService<EnvDoctorRunner>(), provider.GetRequiredService<EnvDoctorRunner>());
    }

    [Fact]
    public void AddEnvDoctor_Configure_AppliesSchemaPath()
    {
        var services = new ServiceCollection();
        services.AddEnvDoctor(o => o.SchemaPath = "schema.json");

        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<EnvDoctorOptions>>().Value;

        Assert.Equal("schema.json", options.SchemaPath);
    }

    [Fact]
    public async Task AddEnvDoctor_TreatWarningsAsErrorsConfigured_ResolvedRunnerFailsOnUndeclaredKey()
    {
        var services = new ServiceCollection();
        services.AddEnvDoctor(o => o.Validation.TreatWarningsAsErrors = true);

        using var provider = services.BuildServiceProvider();
        var runner = provider.GetRequiredService<EnvDoctorRunner>();

        var result = await runner.ValidateAsync(WriteFile("schema.json", Schema), [ValidSource()]);

        Assert.False(result.IsValid);
        Assert.Contains(result.Findings, f =>
            f.Key == "Legacy:Setting" && f.Code == FindingCodes.UndeclaredKey && f.Severity == Severity.Error);
    }

    [Fact]
    public async Task AddEnvDoctor_DefaultValidation_ResolvedRunnerKeepsUndeclaredKeyAsWarning()
    {
        var services = new ServiceCollection();
        services.AddEnvDoctor();

        using var provider = services.BuildServiceProvider();
        var runner = provider.GetRequiredService<EnvDoctorRunner>();

        var result = await runner.ValidateAsync(WriteFile("schema.json", Schema), [ValidSource()]);

        Assert.True(result.IsValid);
        Assert.Contains(result.Findings, f =>
            f.Key == "Legacy:Setting" && f.Code == FindingCodes.UndeclaredKey && f.Severity == Severity.Warning);
    }

    [Fact]
    public async Task AddEnvDoctor_TinyPatternMatchTimeout_ResolvedRunnerReportsInvalidPatternQuickly()
    {
        var services = new ServiceCollection();
        services.AddEnvDoctor(o => o.PatternMatchTimeout = TimeSpan.FromMilliseconds(10));

        using var provider = services.BuildServiceProvider();
        var runner = provider.GetRequiredService<EnvDoctorRunner>();
        var schemaPath = WriteFile("schema.json", Schema);

        // Catastrophic backtracking for ^(a+)+$ on a non-matching input; it would run for ages without a timeout.
        string code = new string('a', 30) + "!";
        var source = new JsonFileConfigSource(WriteFile("appsettings.json",
            $$"""{ "ConnectionStrings": { "Default": "Server=db" }, "Api": { "Code": "{{code}}" } }"""));

        var stopwatch = Stopwatch.StartNew();
        var result = await runner.ValidateAsync(schemaPath, [source]);
        stopwatch.Stop();

        Assert.Contains(result.Findings, f => f.Key == "Api:Code" && f.Code == FindingCodes.InvalidPattern);
        // The default timeout is one second, so a run that took at least that long means the configured value was ignored.
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(1), $"Validation took {stopwatch.Elapsed}.");
    }

    [Fact]
    public async Task AddEnvDoctor_ConfiguredSchemaPath_OverloadsWithoutSchemaPathUseIt()
    {
        var schemaPath = WriteFile("schema.json", """{ "keys": [ { "key": "Api:Key", "kind": "Secret", "required": true } ] }""");
        var source = new JsonFileConfigSource(WriteFile("appsettings.json", "{}"));
        var services = new ServiceCollection();
        services.AddEnvDoctor(o => o.SchemaPath = schemaPath);

        using var provider = services.BuildServiceProvider();
        var runner = provider.GetRequiredService<EnvDoctorRunner>();

        var result = await runner.ValidateAsync([source]);
        var issues = await runner.ScanSecretsAsync([source]);

        Assert.Contains(result.Findings, f => f.Key == "Api:Key" && f.Code == FindingCodes.MissingRequired);
        var issue = Assert.Single(issues);
        Assert.Equal(SecretIssueKind.MissingSecret, issue.Kind);
    }

    [Fact]
    public async Task AddEnvDoctor_NoSchemaPathConfigured_OverloadsWithoutSchemaPathThrow()
    {
        var services = new ServiceCollection();
        services.AddEnvDoctor();

        using var provider = services.BuildServiceProvider();
        var runner = provider.GetRequiredService<EnvDoctorRunner>();
        var source = new JsonFileConfigSource(WriteFile("appsettings.json", "{}"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => runner.ValidateAsync([source]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => runner.ScanSecretsAsync([source]));
    }

    private JsonFileConfigSource ValidSource() =>
        new(WriteFile("appsettings.json", """{ "ConnectionStrings": { "Default": "Server=db" }, "Api": { "Code": "aaa" }, "Legacy": { "Setting": "1" } }"""));

    private string WriteFile(string name, string content)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, content);
        return path;
    }
}
