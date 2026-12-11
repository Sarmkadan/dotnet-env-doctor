using System.Text;

namespace DotnetEnvDoctor;

/// <summary>
/// Reads a <c>.env</c> file (<c>KEY=VALUE</c> per line) into a flat <see cref="ConfigSnapshot"/>.
/// </summary>
/// <remarks>
/// Supported syntax: blank lines and lines starting with <c>#</c> are ignored; an optional leading
/// <c>export </c> is stripped; values may be wrapped in single or double quotes; an unquoted value may end
/// with a <c> # comment</c>; <c>__</c> in keys maps to the <c>:</c> section separator. Later assignments
/// of the same key override earlier ones.
/// <br/>
/// Double-quoted values support the <c>\n</c>, <c>\r</c>, <c>\t</c>, <c>\"</c> and <c>\\</c> escapes;
/// single-quoted values are literal. A quoted value may span several physical lines: the line breaks are
/// kept as <c>\n</c> and the value ends at the closing quote. A value still open at the end of the file is
/// a <see cref="FormatException"/> reported at the line where the value starts.
/// </remarks>
public sealed class DotEnvFileConfigSource : IConfigSource
{
    private readonly string _path;

    /// <summary>
    /// Initializes a new instance of the <see cref="DotEnvFileConfigSource"/> class.
    /// </summary>
    /// <param name="path">Path to the <c>.env</c> file.</param>
    public DotEnvFileConfigSource(string path)
    {
        _path = path ?? throw new ArgumentNullException(nameof(path));
    }

    /// <inheritdoc />
    public string Name => Path.GetFileName(_path);

    /// <inheritdoc />
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    /// <exception cref="FormatException">A non-blank, non-comment line is not a valid <c>KEY=VALUE</c> assignment, or a quoted value is still open at the end of the file.</exception>
    /// <exception cref="OperationCanceledException">The operation was cancelled.</exception>
    public async Task<ConfigSnapshot> ReadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_path))
        {
            throw new FileNotFoundException($"Configuration file not found: '{_path}'.", _path);
        }

        var lines = await File.ReadAllLinesAsync(_path, cancellationToken);

        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < lines.Length; i++)
        {
            var trimmed = lines[i].Trim();
            if (trimmed.Length == 0 || trimmed[0] == '#')
            {
                continue;
            }

            if (!TryParseEntry(lines, i, out var end, out var key, out var value))
            {
                throw new FormatException($"Invalid line {i + 1} in '{_path}': expected KEY=VALUE.");
            }

            values[key] = value;
            i = end;
        }

        return new ConfigSnapshot(Name, values);
    }

    /// <summary>
    /// Parses a single <c>.env</c> line.
    /// </summary>
    /// <param name="line">The raw line, without its line terminator.</param>
    /// <param name="key">The parsed key with <c>__</c> replaced by <c>:</c>; empty when parsing fails.</param>
    /// <param name="value">The parsed value; <c>null</c> never occurs for a successful parse, it is empty for <c>KEY=</c>.</param>
    /// <returns>
    /// <c>true</c> when the line is a <c>KEY=VALUE</c> assignment; <c>false</c> when it is blank, a comment,
    /// has no <c>=</c>, has an empty key, or has an unterminated or badly quoted value.
    /// </returns>
    internal static bool TryParseLine(string line, out string key, out string? value)
    {
        return TryParseEntry(new[] { line }, 0, out _, out key, out value);
    }

    /// <summary>
    /// Parses the assignment that starts at line <paramref name="start"/>. A quoted value whose closing quote is
    /// not on that line continues onto the following lines.
    /// </summary>
    /// <param name="lines">All physical lines of the file, without line terminators.</param>
    /// <param name="start">Index of the line that starts the assignment.</param>
    /// <param name="end">Index of the last line the assignment uses; equal to <paramref name="start"/> for a single-line value.</param>
    /// <param name="key">The parsed key with <c>__</c> replaced by <c>:</c>; empty when parsing fails.</param>
    /// <param name="value">The parsed value; empty for <c>KEY=</c>.</param>
    /// <returns><c>true</c> when the assignment parses; <c>false</c> otherwise, including an unclosed quoted value at the end of <paramref name="lines"/>.</returns>
    private static bool TryParseEntry(string[] lines, int start, out int end, out string key, out string? value)
    {
        key = string.Empty;
        value = null;
        end = start;

        var text = lines[start].Trim();
        if (text.Length == 0 || text[0] == '#')
        {
            return false;
        }

        if (text.StartsWith("export ", StringComparison.Ordinal))
        {
            text = text["export ".Length..].TrimStart();
        }

        var separator = text.IndexOf('=');
        if (separator <= 0)
        {
            return false;
        }

        var name = text[..separator].Trim();
        if (name.Length == 0)
        {
            return false;
        }

        key = name.Replace("__", ":", StringComparison.Ordinal);

        var afterEquals = separator + 1;
        var valueStart = text[afterEquals..].TrimStart();
        if (valueStart.Length > 0 && (valueStart[0] == '"' || valueStart[0] == '\''))
        {
            return TryParseQuotedValue(lines, start, valueStart, out end, out value);
        }

        value = StripTrailingComment(text, afterEquals);
        return true;
    }

    /// <summary>
    /// Parses a quoted value whose opening quote is the first character of <paramref name="raw"/>, the rest of
    /// line <paramref name="start"/>. When the closing quote is not on that line, the value continues onto the
    /// following lines, joined with <c>\n</c>. Anything after the closing quote must be whitespace or a
    /// <c>#</c> comment.
    /// </summary>
    private static bool TryParseQuotedValue(string[] lines, int start, string raw, out int end, out string? value)
    {
        value = null;
        end = start;

        var quote = raw[0];
        var builder = new StringBuilder();
        var segment = raw;
        var line = start;
        var position = 1;

        while (true)
        {
            var closed = false;
            for (; position < segment.Length; position++)
            {
                var c = segment[position];

                if (quote == '"' && c == '\\' && position + 1 < segment.Length && segment[position + 1] is 'n' or 'r' or 't' or '"' or '\\')
                {
                    var escaped = segment[++position];
                    builder.Append(escaped switch
                    {
                        'n' => '\n',
                        'r' => '\r',
                        't' => '\t',
                        _ => escaped,
                    });
                    continue;
                }

                if (c == quote)
                {
                    closed = true;
                    break;
                }

                builder.Append(c);
            }

            if (closed)
            {
                break;
            }

            line++;
            if (line >= lines.Length)
            {
                return false;
            }

            builder.Append('\n');
            segment = lines[line];
            position = 0;
        }

        var rest = segment[(position + 1)..].TrimStart();
        if (rest.Length > 0 && rest[0] != '#')
        {
            return false;
        }

        end = line;
        value = builder.ToString();
        return true;
    }

    /// <summary>
    /// Returns the unquoted value that starts at <paramref name="start"/>, cutting off a trailing
    /// <c> # comment</c> (a <c>#</c> preceded by whitespace) and surrounding whitespace.
    /// </summary>
    private static string StripTrailingComment(string text, int start)
    {
        var end = text.Length;
        for (var i = start + 1; i < text.Length; i++)
        {
            if (text[i] == '#' && char.IsWhiteSpace(text[i - 1]))
            {
                end = i;
                break;
            }
        }

        return text[start..end].Trim();
    }
}
