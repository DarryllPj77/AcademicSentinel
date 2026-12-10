using System.Net.Http.Json;
using System.Text.Json;

namespace AcademicSentinel.Server.Services;

public interface INeonAuthService
{
    bool Enabled { get; }
    Task<NeonAuthReply> PostAsync(string path, object body, string? cookie = null);
    Task<NeonAuthReply> GetSessionAsync(string cookie);
}

public sealed class NeonAuthReply
{
    public int Status { get; init; }
    public string? Code { get; init; }
    public JsonElement Data { get; init; }
    public string? Cookie { get; init; }
    public bool Success => Status is >= 200 and < 300;
    public bool Acknowledged => Success && Data.ValueKind == JsonValueKind.Object
        && Data.TryGetProperty("success", out var value) && value.ValueKind == JsonValueKind.True;
    public string? Subject => UserValue("id");
    public string? Email => UserValue("email");
    public string? Name => UserValue("name");
    public bool Verified => Data.ValueKind == JsonValueKind.Object
        && Data.TryGetProperty("user", out var user) && user.ValueKind == JsonValueKind.Object
        && user.TryGetProperty("emailVerified", out var value) && value.ValueKind == JsonValueKind.True;
    private string? UserValue(string name) => Data.ValueKind == JsonValueKind.Object
        && Data.TryGetProperty("user", out var user) && user.ValueKind == JsonValueKind.Object
        && user.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

/// <summary>Server-side bridge to this deployment's managed Better Auth API.</summary>
public sealed class NeonAuthService(HttpClient http, IConfiguration config) : INeonAuthService
{
    public bool Enabled => !string.IsNullOrWhiteSpace(config["NeonAuth:BaseUrl"]);

    public Task<NeonAuthReply> PostAsync(string path, object body, string? cookie = null) => SendAsync(HttpMethod.Post, path, body, cookie);
    public Task<NeonAuthReply> GetSessionAsync(string cookie) => SendAsync(HttpMethod.Get, "get-session", null, cookie);

    private async Task<NeonAuthReply> SendAsync(HttpMethod method, string path, object? body, string? cookie)
    {
        if (!Enabled) return new() { Status = 503, Code = "AUTH_UNAVAILABLE" };
        var root = new Uri(config["NeonAuth:BaseUrl"]!.TrimEnd('/') + "/");
        // Keep credentials on the explicitly configured managed Neon Auth host.
        if (root.Scheme != "https" || !root.Host.EndsWith(".neon.tech", StringComparison.OrdinalIgnoreCase)
            || !root.Host.Contains(".neonauth.", StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(root.UserInfo) || !root.IsDefaultPort || !string.IsNullOrEmpty(root.Query)
            || path.Contains("..") || path.StartsWith('/') || path.Contains(':'))
            throw new InvalidOperationException("NeonAuth:BaseUrl must be a managed Neon Auth HTTPS URL.");

        using var request = new HttpRequestMessage(method, new Uri(root, path));
        request.Headers.Add("Origin", config["NeonAuth:Origin"] ?? "https://academic-sentinel-testing.onrender.com");
        if (cookie is not null) request.Headers.Add("Cookie", cookie);
        if (body is not null) request.Content = JsonContent.Create(body);
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
            // Bound reading as well as connection setup; never log credentials, OTPs, or bodies.
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await response.Content.LoadIntoBufferAsync(128 * 1024, deadline.Token);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(deadline.Token));
            var data = json.RootElement.Clone();
            var code = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("code", out var error)
                && error.ValueKind == JsonValueKind.String ? error.GetString() : null;
            // Cookies are request-scoped. A pooled CookieContainer would mix different users.
            var cookies = response.Headers.TryGetValues("Set-Cookie", out var values)
                ? string.Join("; ", values.Select(value => value.Split(';', 2)[0])
                    .Where(value => value.StartsWith("__Secure-neon-auth.session_token=", StringComparison.Ordinal)
                        || value.StartsWith("neon-auth.session_token=", StringComparison.Ordinal))) : null;
            return new() { Status = (int)response.StatusCode, Code = code, Data = data, Cookie = string.IsNullOrWhiteSpace(cookies) ? null : cookies };
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
        {
            return new() { Status = 503, Code = "AUTH_UNAVAILABLE" };
        }
    }
}
