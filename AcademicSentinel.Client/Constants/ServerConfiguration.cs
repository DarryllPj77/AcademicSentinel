using System;
using System.IO;
using System.Text.Json;

namespace AcademicSentinel.Client.Constants
{
    public static class ServerConfiguration
    {
        public static string LoadBaseUrl()
        {
            var locator = Velopack.Locators.VelopackLocator.Current;
            return LoadBaseUrl(Environment.GetEnvironmentVariable("ACADEMIC_SENTINEL_SERVER_URL"),
                AppContext.BaseDirectory, locator?.CurrentlyInstalledVersion != null ? locator.RootAppDir : null);
        }

        internal static string LoadBaseUrl(string environmentUrl, string applicationDirectory, string installationRoot)
        {
            if (!string.IsNullOrWhiteSpace(environmentUrl)) return ResolveBaseUrl(environmentUrl, null);
            var path = Path.Combine(applicationDirectory, "server.json");
            if (!string.IsNullOrWhiteSpace(installationRoot))
            {
                var persistentPath = Path.Combine(installationRoot, "server.json");
                if (!File.Exists(persistentPath) && File.Exists(path)
                    && !string.Equals(Path.GetFullPath(path), Path.GetFullPath(persistentPath), StringComparison.OrdinalIgnoreCase))
                {
                    // Keep per-install settings outside the versioned binaries replaced by Velopack.
                    Directory.CreateDirectory(installationRoot);
                    try { File.Copy(path, persistentPath, overwrite: false); }
                    catch (IOException) when (File.Exists(persistentPath)) { }
                }
                if (File.Exists(persistentPath)) path = persistentPath;
            }
            return ResolveBaseUrl(
                environmentUrl,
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
