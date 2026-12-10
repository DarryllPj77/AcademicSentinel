namespace AcademicSentinel.Server.Services;

/// <summary>Explicitly approved dummy identities for the shared demonstration deployment.</summary>
public sealed class TestAccountPolicy(IConfiguration config)
{
    public bool Allows(string? email) => email is not null
        && string.Equals(config["Deployment:Mode"], "Testing", StringComparison.OrdinalIgnoreCase)
        && bool.TryParse(config["TestAccounts:Enabled"], out var enabled) && enabled
        && (config["TestAccounts:AllowedEmails"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Contains(email, StringComparer.OrdinalIgnoreCase);
}
