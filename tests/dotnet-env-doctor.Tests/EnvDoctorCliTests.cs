using DotnetEnvDoctor.Cli;

namespace DotnetEnvDoctor.Tests;

public sealed class EnvDoctorCliTests : IDisposable
{
    private const string Schema = """
        { "keys": [
            { "key": "ConnectionStrings:Default", "kind": "String", "required": true },
            { "key": "Api:Key", "kind": "Secret", "required": true }
        ] }
        """;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "envdoctor-cli-" + Guid.NewGuid().ToString("N"));

    public EnvDoctorCliTests()
    {
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public async Task RunAsync_ValidateValidConfig_ReturnsZero()
    {
        var schema = WriteFile("schema.json", Schema);
        var json = WriteFile("appsettings.json", """{ "ConnectionStrings": { "Default": "Server=db" }, "Api": { "Key": "x" } }""");

        var (exitCode, _, _) = await Run("validate", "--schema", schema, "--json", json);

        Assert.Equal(0, exitCode);
    }

    [Fact]
    public async Task RunAsync_ValidateMissingRequiredKey_ReturnsOneAndPrintsCode()
    {
        var schema = WriteFile("schema.json", Schema);
        var json = WriteFile("appsettings.json", """{ "ConnectionStrings": { "Default": "Server=db" } }""");

        var (exitCode, stdout, _) = await Run("validate", "--schema", schema, "--json", json);

        Assert.Equal(1, exitCode);
        Assert.Contains("ED001", stdout);
    }

    [Fact]
    public async Task RunAsync_DiffIdenticalFiles_ReturnsZero()
    {
        var left = WriteFile("a.json", """{ "Mode": "on" }""");
        var right = WriteFile("b.json", """{ "Mode": "on" }""");

        var (exitCode, stdout, _) = await Run("diff", left, right);

        Assert.Equal(0, exitCode);
        Assert.Contains("No differences.", stdout);
    }

    [Fact]
    public async Task RunAsync_DiffDifferentFiles_ReturnsOne()
    {
        var left = WriteFile("a.json", """{ "Mode": "on" }""");
        var right = WriteFile("b.json", """{ "Mode": "off" }""");

        var (exitCode, stdout, _) = await Run("diff", left, right);

        Assert.Equal(1, exitCode);
        Assert.Contains("~ Mode", stdout);
    }

    [Fact]
    public async Task RunAsync_SecretsMissingSecret_ReturnsOne()
    {
        var schema = WriteFile("schema.json", Schema);
        var json = WriteFile("appsettings.json", """{ "ConnectionStrings": { "Default": "Server=db" } }""");

        var (exitCode, stdout, _) = await Run("secrets", "--schema", schema, "--json", json);

        Assert.Equal(1, exitCode);
        Assert.Contains("Api:Key", stdout);
    }

    [Fact]
    public async Task RunAsync_UnknownFlag_ReturnsUsageExitCodeAndNamesFlag()
    {
        var schema = WriteFile("schema.json", Schema);
        var json = WriteFile("appsettings.json", """{ "ConnectionStrings": { "Default": "Server=db" } }""");

        var (exitCode, _, stderr) = await Run("validate", "--schema", schema, "--json", json, "--bogus");

        Assert.Equal(EnvDoctorCli.UsageExitCode, exitCode);
        Assert.Contains("--bogus", stderr);
    }

    [Fact]
    public async Task RunAsync_MissingFile_ReturnsNoInputExitCodeWithoutStackTrace()
    {
        var schema = WriteFile("schema.json", Schema);
        var missing = Path.Combine(_dir, "missing.json");

        var (exitCode, _, stderr) = await Run("validate", "--schema", schema, "--json", missing);

        Assert.Equal(EnvDoctorCli.NoInputExitCode, exitCode);
        Assert.StartsWith("error: ", stderr);
        Assert.Single(stderr.TrimEnd().Split(Environment.NewLine));
    }

    [Fact]
    public async Task RunAsync_SourcesGiven_LaterSourceOverridesEarlier()
    {
        var schema = WriteFile("schema.json", """{ "keys": [ { "key": "Environment:Name", "pattern": "^prod$" } ] }""");
        var prod = WriteFile("prod.json", """{ "Environment": { "Name": "prod" } }""");
        var dev = WriteFile("dev.json", """{ "Environment": { "Name": "dev" } }""");

        // dev is last, so it wins and fails the pattern.
        var (devLast, _, _) = await Run("validate", "--schema", schema, "--json", prod, "--json", dev);
        // prod is last, so it wins and passes.
        var (prodLast, _, _) = await Run("validate", "--schema", schema, "--json", dev, "--json", prod);

        Assert.Equal(1, devLast);
        Assert.Equal(0, prodLast);
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> Run(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exitCode = await EnvDoctorCli.RunAsync(args, stdout, stderr);

        return (exitCode, stdout.ToString(), stderr.ToString());
    }

    private string WriteFile(string name, string content)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, content);
        return path;
    }
}
