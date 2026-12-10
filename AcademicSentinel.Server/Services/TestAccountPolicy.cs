using System.Text.RegularExpressions;

namespace AcademicSentinel.Server.Services;

/// <summary>Explicitly approved dummy identities for the shared demonstration deployment.</summary>
public sealed class TestAccountPolicy(IConfiguration config)
{
    private static readonly Regex DummyAddress = new(
        @"\A(?:(?:teacher|instructor)(?:[._-]?[0-9]+)?@feutech\.edu\.ph|student(?:[._-]?[0-9]+)?@fit\.edu\.ph)\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public bool Allows(string? email)
    {
        if (string.IsNullOrWhiteSpace(email)
            || !string.Equals(config["Deployment:Mode"], "Testing", StringComparison.OrdinalIgnoreCase)
            || !bool.TryParse(config["TestAccounts:Enabled"], out var enabled) || !enabled)
            return false;
        email = email.Trim();
        return (email.Length <= 254 && DummyAddress.IsMatch(email))
            || (config["TestAccounts:AllowedEmails"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Contains(email, StringComparer.OrdinalIgnoreCase);
    }
}
