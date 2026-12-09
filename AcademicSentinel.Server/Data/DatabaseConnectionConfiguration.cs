using Npgsql;

namespace AcademicSentinel.Server.Data;

public static class DatabaseConnectionConfiguration
{
    public static string Resolve(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException("Configure DATABASE_URL or ConnectionStrings:DefaultConnection.");

        if (!value.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase)
            && !value.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
            return value;

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || string.IsNullOrWhiteSpace(uri.Host)
            || string.IsNullOrWhiteSpace(uri.UserInfo)
            || uri.AbsolutePath.Length <= 1)
            throw new InvalidOperationException("DATABASE_URL must contain a PostgreSQL host, database, and username.");

        var credentials = uri.UserInfo.Split(':', 2);
        // A builder safely quotes escaped passwords containing semicolons or quotes.
        // Neon presents a publicly trusted certificate: verify its chain and hostname.
        return new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.Port > 0 ? uri.Port : 5432,
            Database = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/')),
            Username = Uri.UnescapeDataString(credentials[0]),
            Password = credentials.Length == 2 ? Uri.UnescapeDataString(credentials[1]) : string.Empty,
            SslMode = SslMode.VerifyFull,
            ChannelBinding = ChannelBinding.Require,
            Timeout = 30
        }.ConnectionString;
    }
}
