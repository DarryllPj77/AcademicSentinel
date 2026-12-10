using System.Net;
using System.Net.Http;
using System.Text.Json;
using AcademicSentinel.Server.Services;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace AcademicSentinel.Tests;

public sealed class NeonAuthTransportTests
{
    private static IConfiguration Config(string? root = "https://ep-test.neonauth.c-5.ap-southeast-1.aws.neon.tech/academicsentinel/auth") =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["NeonAuth:BaseUrl"] = root }).Build();

    [Fact]
    public async Task Different_users_cookies_never_leak_between_pooled_requests()
    {
        using var handler = new Handler(); using var http = new HttpClient(handler);
        var neon = new NeonAuthService(http, Config());
        var first = await neon.PostAsync("sign-in/email", new { email = "first@gmail.com", password = "secret" });
        await neon.GetSessionAsync(first.Cookie!);
        await neon.PostAsync("sign-in/email", new { email = "second@gmail.com", password = "secret" });
        Assert.Null(handler.RequestCookies[0]);
        Assert.Equal("__Secure-neon-auth.session_token=first-cookie", handler.RequestCookies[1]);
        Assert.Null(handler.RequestCookies[2]);
        Assert.Equal("https://ep-test.neonauth.c-5.ap-southeast-1.aws.neon.tech/academicsentinel/auth/sign-in/email", handler.LastUrl);
    }

    [Theory]
    [InlineData("http://ep-test.neonauth.neon.tech/auth")]
    [InlineData("https://attacker.example/auth")]
    [InlineData("https://ep-test.neonauth.neon.tech:8443/auth")]
    public async Task Credentials_cannot_be_forwarded_to_untrusted_configured_host(string root)
    {
        using var handler = new Handler(); using var http = new HttpClient(handler);
        await Assert.ThrowsAsync<InvalidOperationException>(() => new NeonAuthService(http, Config(root)).PostAsync("sign-in/email", new { password = "secret" }));
        Assert.Empty(handler.RequestCookies);
    }

    [Fact]
    public async Task Provider_errors_are_sanitized_and_not_returned_as_credential_echoes()
    {
        using var handler = new Handler { Content = "not-json-secret-details" }; using var http = new HttpClient(handler);
        var result = await new NeonAuthService(http, Config()).PostAsync("sign-in/email", new { password = "secret" });
        Assert.Equal(503, result.Status); Assert.Equal("AUTH_UNAVAILABLE", result.Code);
        Assert.False(result.Verified); Assert.False(result.Acknowledged);
    }

    [Theory]
    [InlineData("{\"message\":\"Use at least 8 characters\",\"code\":\"PASSWORD_TOO_SHORT\"}", "Use at least 8 characters")]
    [InlineData("<html>error</html>", "fallback")]
    [InlineData("{\"unexpected\":true}", "fallback")]
    public void Client_displays_server_message_without_raw_json(string body, string expected) =>
        Assert.Equal(expected, Client.Services.AuthService.ServerMessage(body, "fallback"));

    private sealed class Handler : HttpMessageHandler
    {
        public List<string?> RequestCookies { get; } = new();
        public string? LastUrl;
        public string Content = JsonSerializer.Serialize(new { user = new { id = "user", email = "first@gmail.com", emailVerified = true } });
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastUrl = request.RequestUri!.ToString();
            RequestCookies.Add(request.Headers.TryGetValues("Cookie", out var values) ? string.Join("; ", values) : null);
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Content) };
            response.Headers.Add("Set-Cookie", "__Secure-neon-auth.session_token=first-cookie; Path=/; Secure; HttpOnly");
            return Task.FromResult(response);
        }
    }
}
