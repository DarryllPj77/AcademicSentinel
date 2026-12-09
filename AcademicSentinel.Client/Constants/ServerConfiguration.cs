using System;
using System.IO;
using System.Text.Json;

namespace AcademicSentinel.Client.Constants
{
    public static class ServerConfiguration
    {
        public static string LoadBaseUrl()
        {
            var path = Path.Combine(AppContext.BaseDirectory, "server.json");
            return ResolveBaseUrl(
                Environment.GetEnvironmentVariable("ACADEMIC_SENTINEL_SERVER_URL"),
                File.Exists(path) ? File.ReadAllText(path) : null);
        }

        public static string ResolveBaseUrl(string environmentUrl, string json)
        {
            string url = environmentUrl;
            if (string.IsNullOrWhiteSpace(url) && !string.IsNullOrWhiteSpace(json))
            {
                using var document = JsonDocument.Parse(json);
                if (!document.RootElement.TryGetProperty("ServerUrl", out var property)
                    || property.ValueKind != JsonValueKind.String)
                    throw new InvalidOperationException("server.json must contain a ServerUrl string.");
                url = property.GetString();
                if (string.IsNullOrWhiteSpace(url))
                    throw new InvalidOperationException("ServerUrl in server.json must not be empty.");
            }

            url = string.IsNullOrWhiteSpace(url) ? "https://localhost:7123" : url.Trim();
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
                || !string.IsNullOrEmpty(uri.UserInfo)
                || !string.IsNullOrEmpty(uri.Query)
                || !string.IsNullOrEmpty(uri.Fragment))
                throw new InvalidOperationException("ServerUrl must be an HTTP or HTTPS URL without credentials, a query, or a fragment.");

            return url.TrimEnd('/');
        }
    }
}
