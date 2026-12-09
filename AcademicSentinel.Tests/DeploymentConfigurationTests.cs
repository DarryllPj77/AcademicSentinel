using AcademicSentinel.Client.Constants;
using AcademicSentinel.Server.Data;
using Npgsql;
using Xunit;

namespace AcademicSentinel.Tests;

public sealed class DeploymentConfigurationTests
{
    [Fact]
    public void Neon_url_preserves_escaped_credentials_and_verifies_TLS()
    {
        var value = DatabaseConnectionConfiguration.Resolve(
            "postgresql://test:p%3Ba%22ss%3A%40%2F@example.neon.tech/academic%20sentinel?sslmode=require&channel_binding=require");
        var parsed = new NpgsqlConnectionStringBuilder(value);
        Assert.Equal("p;a\"ss:@/", parsed.Password);
        Assert.Equal("academic sentinel", parsed.Database);
        Assert.Equal(5432, parsed.Port);
        Assert.Equal(SslMode.VerifyFull, parsed.SslMode);
        Assert.Equal(ChannelBinding.Require, parsed.ChannelBinding);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("postgresql://example.neon.tech/db")]
    [InlineData("postgresql://user:password@example.neon.tech/")]
    public void Missing_cloud_database_settings_fail_before_connecting(string? value)
        => Assert.Throws<InvalidOperationException>(() => DatabaseConnectionConfiguration.Resolve(value));

    [Fact]
    public void Local_database_connection_remains_supported()
    {
        const string value = "Host=localhost;Port=5432;Database=academicsentinel;Username=postgres";
        Assert.Equal(value, DatabaseConnectionConfiguration.Resolve(value));
    }

    [Fact]
    public void Environment_override_takes_priority_over_stale_client_file()
        => Assert.Equal("https://new.example.com", ServerConfiguration.ResolveBaseUrl(
            "https://new.example.com/", "{\"ServerUrl\":\"https://old.example.com\"}"));

    [Fact]
    public void Client_package_can_select_cloud_server_without_recompiling()
        => Assert.Equal("https://test.example.com", ServerConfiguration.ResolveBaseUrl(
            null!, "{\"ServerUrl\":\"https://test.example.com/\"}"));

    [Fact]
    public void Missing_client_file_preserves_local_development()
        => Assert.Equal("https://localhost:7123", ServerConfiguration.ResolveBaseUrl(null!, null!));

    [Theory]
    [InlineData("{\"ServerUrl\":\"\"}")]
    [InlineData("{}")]
    [InlineData("{\"ServerUrl\":\"https://user:password@example.com\"}")]
    [InlineData("{\"ServerUrl\":\"https://example.com?access_token=secret\"}")]
    [InlineData("{\"ServerUrl\":\"file:///C:/server\"}")]
    public void Invalid_client_configuration_does_not_silently_use_localhost(string json)
        => Assert.Throws<InvalidOperationException>(() => ServerConfiguration.ResolveBaseUrl(null!, json));
}
