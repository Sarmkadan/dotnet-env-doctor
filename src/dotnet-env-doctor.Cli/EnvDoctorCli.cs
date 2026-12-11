using DotnetEnvDoctor;

namespace DotnetEnvDoctor.Cli;

/// <summary>
/// Command-line front end for <see cref="EnvDoctorRunner"/>, shipped as the <c>env-doctor</c> tool.
/// </summary>
/// <remarks>
/// Configuration sources are collected in the order their options appear on the command line, so a later
/// <c>--json</c>, <c>--dotenv</c> or <c>--env</c> overrides an earlier one, as in ASP.NET Core.
/// </remarks>
public static class EnvDoctorCli
{
    /// <summary>Exit code for invalid command-line usage (<c>EX_USAGE</c>).</summary>
    public const int UsageExitCode = 64;

    /// <summary>Exit code when a schema or source file is malformed (<c>EX_DATAERR</c>).</summary>
    public const int DataErrorExitCode = 65;

    /// <summary>Exit code when a schema or source file does not exist (<c>EX_NOINPUT</c>).</summary>
    public const int NoInputExitCode = 66;

    private const string Usage = """
        Usage:
          env-doctor validate --schema <path> <source>... [--format text|json] [--warnings-as-errors]
          env-doctor diff <left.json> <right.json> [--schema <path>] [--format text|json]
          env-doctor diff <source> <source> [--schema <path>] [--format text|json]
          env-doctor secrets --schema <path> <source>... [--format text|json]

        Sources, in override order (the last one wins):
          --json <path>      appsettings-style JSON file (repeatable)
          --dotenv <path>    .env file (repeatable)
          --env [prefix]     process environment variables, optionally filtered by prefix

        diff takes exactly two sources. Bare paths given to diff are JSON files.

        Exit codes:
          0   valid / no secret issues / no differences
          1   validation errors, secret issues, or differences found by diff
          2   secrets: only warnings (UndeclaredSecretLike)
          64  usage error
          65  a schema or source file is malformed
          66  a schema or source file does not exist
        """;

    /// <summary>
    /// Parses <paramref name="args"/>, runs the requested command and writes its report.
    /// </summary>
    /// <param name="args">Command-line arguments, without the program name.</param>
    /// <param name="output">Receives the report, or the usage text for <c>--help</c>.</param>
    /// <param name="error">Receives usage errors and one-line file errors. Never contains configuration values.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// The exit code: the runner's code for <c>validate</c> and <c>secrets</c>, <c>0</c> or <c>1</c> for <c>diff</c>,
    /// <c>0</c> for <c>--help</c>, or <see cref="UsageExitCode"/>, <see cref="DataErrorExitCode"/> or <see cref="NoInputExitCode"/>.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="args"/>, <paramref name="output"/> or <paramref name="error"/> is <c>null</c>.</exception>
    public static async Task<int> RunAsync(
        string[] args,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        if (args.Any(arg => arg is "--help" or "-h"))
        {
            output.WriteLine(Usage);
            return 0;
        }

        Invocation invocation;
        try
        {
            invocation = Parse(args);
        }
        catch (UsageException ex)
        {
            error.WriteLine($"error: {ex.Message}");
            error.WriteLine("Run 'env-doctor --help' for usage.");
            return UsageExitCode;
        }

        try
        {
            return await ExecuteAsync(invocation, output, cancellationToken);
        }
        catch (FileNotFoundException ex)
        {
            error.WriteLine($"error: {ex.Message}");
            return NoInputExitCode;
        }
        catch (FormatException ex)
        {
            error.WriteLine($"error: {ex.Message}");
            return DataErrorExitCode;
        }
    }

    private static Invocation Parse(string[] args)
    {
        if (args.Length == 0)
        {
            throw new UsageException("no command given");
        }

        var command = args[0];
        if (command is not ("validate" or "diff" or "secrets"))
        {
            throw new UsageException($"unknown command '{command}'");
        }

        var invocation = new Invocation(command);
        for (var i = 1; i < args.Length; i++)
        {
            var arg = args[i];
            switch (arg)
            {
                case "--json":
                    invocation.Sources.Add(new JsonFileConfigSource(RequireValue(args, ref i)));
                    break;

                case "--dotenv":
                    invocation.Sources.Add(new DotEnvFileConfigSource(RequireValue(args, ref i)));
                    break;

                case "--env":
                    var prefix = OptionalValue(args, ref i);
                    invocation.Sources.Add(new EnvironmentConfigSource(string.IsNullOrEmpty(prefix) ? null : prefix));
                    break;

                case "--schema":
                    invocation.SchemaPath = RequireValue(args, ref i);
                    break;

                case "--format":
                    invocation.Format = RequireValue(args, ref i) switch
                    {
                        "text" => OutputFormat.Text,
                        "json" => OutputFormat.Json,
                        _ => throw new UsageException("--format expects 'text' or 'json'"),
                    };
                    break;

                case "--warnings-as-errors":
                    invocation.WarningsAsErrors = true;
                    break;

                default:
                    if (arg.StartsWith('-'))
                    {
                        throw new UsageException($"unknown option '{arg}'");
                    }

                    if (command != "diff")
                    {
                        throw new UsageException($"unexpected argument '{arg}' for '{command}'");
                    }

                    invocation.Sources.Add(new JsonFileConfigSource(arg));
                    break;
            }
        }

        Validate(invocation);
        return invocation;
    }

    private static void Validate(Invocation invocation)
    {
        if (invocation.WarningsAsErrors && invocation.Command != "validate")
        {
            throw new UsageException("--warnings-as-errors applies only to 'validate'");
        }

        switch (invocation.Command)
        {
            case "diff":
                if (invocation.Sources.Count != 2)
                {
                    throw new UsageException($"'diff' needs exactly two sources, got {invocation.Sources.Count}");
                }

                break;

            default:
                if (invocation.SchemaPath is null)
                {
                    throw new UsageException($"'{invocation.Command}' requires --schema <path>");
                }

                if (invocation.Sources.Count == 0)
                {
                    throw new UsageException($"'{invocation.Command}' requires at least one source (--json, --dotenv or --env)");
                }

                break;
        }
    }

    private static async Task<int> ExecuteAsync(Invocation invocation, TextWriter output, CancellationToken ct)
    {
        var runner = new EnvDoctorRunner();

        switch (invocation.Command)
        {
            case "validate":
            {
                var options = new ValidationOptions { TreatWarningsAsErrors = invocation.WarningsAsErrors };
                var result = await runner.ValidateAsync(invocation.SchemaPath!, invocation.Sources, options, ct);
                WriteValidation(result, invocation.Format, output);
                return EnvDoctorRunner.ToExitCode(result);
            }

            case "secrets":
            {
                var issues = await runner.ScanSecretsAsync(invocation.SchemaPath!, invocation.Sources, ct);
                WriteSecrets(issues, invocation.Format, output);
                return EnvDoctorRunner.ToExitCode(issues);
            }

            default:
            {
                var diff = await runner.DiffAsync(invocation.Sources[0], invocation.Sources[1], invocation.SchemaPath, ct);
                WriteDiff(diff, invocation.Format, output);
                return diff.IsIdentical ? 0 : 1;
            }
        }
    }

    private static void WriteValidation(ValidationResult result, OutputFormat format, TextWriter output)
    {
        if (format == OutputFormat.Json)
        {
            output.WriteLine(JsonReportWriter.Write(result));
            return;
        }

        if (result.Findings.Count == 0)
        {
            output.WriteLine("No findings.");
            return;
        }

        foreach (var finding in result.Findings)
        {
            var source = finding.Source is null ? string.Empty : $" [{finding.Source}]";
            output.WriteLine($"{finding.Severity} {finding.Code} {finding.Key}: {finding.Message}{source}");
        }
    }

    private static void WriteSecrets(IReadOnlyList<SecretIssue> issues, OutputFormat format, TextWriter output)
    {
        if (format == OutputFormat.Json)
        {
            output.WriteLine(JsonReportWriter.Write(issues));
            return;
        }

        if (issues.Count == 0)
        {
            output.WriteLine("No secret issues.");
            return;
        }

        foreach (var issue in issues)
        {
            output.WriteLine($"[{issue.Kind}] {issue.Key} ({issue.Source ?? "no source"}): {issue.Message}");
        }
    }

    private static void WriteDiff(DiffResult diff, OutputFormat format, TextWriter output)
    {
        if (format == OutputFormat.Json)
        {
            output.WriteLine(JsonReportWriter.Write(diff));
            return;
        }

        output.WriteLine($"{diff.LeftName} vs {diff.RightName}");
        if (diff.IsIdentical)
        {
            output.WriteLine("No differences.");
            return;
        }

        foreach (var entry in diff.Entries)
        {
            var line = entry.Kind switch
            {
                DiffKind.OnlyInLeft => $"- {entry.Key} = {entry.LeftValue}",
                DiffKind.OnlyInRight => $"+ {entry.Key} = {entry.RightValue}",
                _ => $"~ {entry.Key}: {entry.LeftValue} -> {entry.RightValue}",
            };

            output.WriteLine(line);
        }
    }

    private static string RequireValue(string[] args, ref int index)
    {
        var option = args[index];
        if (index + 1 >= args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
        {
            throw new UsageException($"'{option}' requires a value");
        }

        index++;
        return args[index];
    }

    private static string? OptionalValue(string[] args, ref int index)
    {
        if (index + 1 >= args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
        {
            return null;
        }

        index++;
        return args[index];
    }

    private enum OutputFormat
    {
        Text,
        Json,
    }

    private sealed class Invocation(string command)
    {
        public string Command { get; } = command;

        public List<IConfigSource> Sources { get; } = [];

        public string? SchemaPath { get; set; }

        public OutputFormat Format { get; set; } = OutputFormat.Text;

        public bool WarningsAsErrors { get; set; }
    }

    private sealed class UsageException(string message) : Exception(message);
}
