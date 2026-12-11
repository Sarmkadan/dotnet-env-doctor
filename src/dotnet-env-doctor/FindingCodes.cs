namespace DotnetEnvDoctor;

/// <summary>
/// Stable machine-readable codes for <see cref="Finding"/> instances. Codes never change once published.
/// </summary>
public static class FindingCodes
{
    /// <summary>ED001: a key declared as required is missing or has an empty value.</summary>
    public const string MissingRequired = "ED001";

    /// <summary>ED002: a key's value does not match the <see cref="ConfigValueKind"/> declared for it.</summary>
    public const string KindMismatch = "ED002";

    /// <summary>ED003: a key's value does not match the regular expression declared for it.</summary>
    public const string PatternMismatch = "ED003";

    /// <summary>ED004: a key is present in the snapshot but not declared in the schema.</summary>
    public const string UndeclaredKey = "ED004";

    /// <summary>ED005: a key's declared pattern cannot be compiled or failed to match within the timeout.</summary>
    public const string InvalidPattern = "ED005";

    /// <summary>ED101: a key declared as <c>Secret</c> or <c>ConnectionString</c> has no value in any source. Maps <see cref="SecretIssueKind.MissingSecret"/>.</summary>
    public const string MissingSecret = "ED101";

    /// <summary>ED102: a secret key has a real value in a file matched by <see cref="SecretDetectorOptions.CommittedFilePatterns"/>. Maps <see cref="SecretIssueKind.SecretInCommittedFile"/>.</summary>
    public const string SecretInCommittedFile = "ED102";

    /// <summary>ED103: a value looks like a credential but its key is not declared as a secret. Maps <see cref="SecretIssueKind.UndeclaredSecretLike"/>.</summary>
    public const string UndeclaredSecretLike = "ED103";

    /// <summary>ED104: a secret still holds a placeholder value such as <c>CHANGEME</c>. Maps <see cref="SecretIssueKind.PlaceholderValue"/>.</summary>
    public const string PlaceholderValue = "ED104";
}
