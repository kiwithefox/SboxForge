using System.Globalization;
using System.Net;
using System.Text.Json;

namespace SboxForge.Core.Support;

/// <summary>Result of a check against the GitHub Releases feed of SboxForge.</summary>
public sealed class UpdateCheckResult
{
    public bool HasUpdate { get; set; }
    public string CurrentVersion { get; set; } = "";
    public string LatestVersion { get; set; } = "";
    public string ReleaseName { get; set; } = "";
    public string ReleaseUrl { get; set; } = "";
    public string PublishedAt { get; set; } = "";
    public string Notes { get; set; } = "";
    public string DownloadUrl { get; set; } = "";
    public string Error { get; set; } = "";
    public bool Succeeded => Error.Length == 0 && LatestVersion.Length > 0;
}

/// <summary>
/// Checks GitHub for a newer SboxForge release. Only reads the public release API; nothing is downloaded or installed
/// automatically. The parsing helpers are pure so the release handling can be tested without a network.
/// </summary>
public static class UpdateChecker
{
    public const string DefaultRepository = "kiwithefox/SboxForge";
    public const int MaxNotesLength = 4000;
    public const string ReleasesPageUrl = "https://github.com/kiwithefox/SboxForge/releases/latest";

    private static readonly Uri LatestReleaseApi = new($"https://api.github.com/repos/{DefaultRepository}/releases/latest");

    public static async Task<UpdateCheckResult> CheckAsync(string currentVersion, string repository = DefaultRepository, CancellationToken ct = default)
    {
        var result = new UpdateCheckResult { CurrentVersion = NormalizeVersion(currentVersion) };
        try
        {
            Uri uri = string.Equals(repository, DefaultRepository, StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(repository)
                ? LatestReleaseApi
                : new Uri($"https://api.github.com/repos/{repository.Trim().Trim('/')}/releases/latest");
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("SboxForge-UpdateCheck");
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            using HttpResponseMessage response = await http.GetAsync(uri, ct).ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                result.Error = response.StatusCode == HttpStatusCode.NotFound
                    ? "No published release was found on GitHub yet."
                    : $"GitHub returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).";
                return result;
            }
            return ParseRelease(body, currentVersion, result);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            result.Error = "The update check timed out. Check your internet connection and try again.";
            return result;
        }
        catch (Exception ex)
        {
            result.Error = "The update check failed: " + ex.Message;
            return result;
        }
    }

    /// <summary>Parses the JSON of the GitHub "latest release" endpoint and compares its tag with <paramref name="currentVersion"/>.</summary>
    public static UpdateCheckResult ParseRelease(string json, string currentVersion)
        => ParseRelease(json, currentVersion, new UpdateCheckResult { CurrentVersion = NormalizeVersion(currentVersion) });

    private static UpdateCheckResult ParseRelease(string json, string currentVersion, UpdateCheckResult result)
    {
        result.CurrentVersion = NormalizeVersion(currentVersion);
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                result.Error = "GitHub returned an unexpected release response.";
                return result;
            }
            if (!doc.RootElement.TryGetProperty("tag_name", out JsonElement tagEl) || tagEl.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(tagEl.GetString()))
            {
                result.Error = "The latest GitHub release has no version tag.";
                return result;
            }
            result.LatestVersion = NormalizeVersion(tagEl.GetString());
            result.ReleaseName = GetString(doc.RootElement, "name").Trim();
            result.ReleaseUrl = GetString(doc.RootElement, "html_url").Trim();
            if (result.ReleaseUrl.Length == 0) result.ReleaseUrl = ReleasesPageUrl;
            result.PublishedAt = GetString(doc.RootElement, "published_at").Trim();
            string notes = GetString(doc.RootElement, "body").Trim();
            result.Notes = notes.Length > MaxNotesLength ? notes[..MaxNotesLength].TrimEnd() + "\n..." : notes;
            result.DownloadUrl = FindSetupAsset(doc.RootElement);
            result.HasUpdate = CompareVersions(result.LatestVersion, result.CurrentVersion) > 0;
            result.Error = "";
            return result;
        }
        catch (JsonException)
        {
            result.Error = "GitHub returned a response that is not valid JSON.";
            return result;
        }
    }

    private static string GetString(JsonElement obj, string name)
        => obj.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.String ? el.GetString() ?? "" : "";

    private static string FindSetupAsset(JsonElement root)
    {
        if (!root.TryGetProperty("assets", out JsonElement assets) || assets.ValueKind != JsonValueKind.Array) return "";
        string fallback = "";
        foreach (JsonElement asset in assets.EnumerateArray())
        {
            if (asset.ValueKind != JsonValueKind.Object) continue;
            string name = GetString(asset, "name");
            string url = GetString(asset, "browser_download_url").Trim();
            if (url.Length == 0) continue;
            if (name.StartsWith("SboxForge-Setup", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return url;
            if (fallback.Length == 0 && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) fallback = url;
        }
        return fallback;
    }

    /// <summary>Strips whitespace and a leading "v" (" v1.2.3 " becomes "1.2.3").</summary>
    public static string NormalizeVersion(string? version)
    {
        string v = (version ?? "").Trim();
        if (v.StartsWith("v", StringComparison.OrdinalIgnoreCase)) v = v[1..].Trim();
        return v;
    }

    /// <summary>
    /// Compares dotted version numbers. Missing parts count as zero, so 1.0.0 equals 1.0.0.0. Text after a dash or a
    /// plus sign is ignored (1.2.0-beta compares equal to 1.2.0).
    /// </summary>
    public static int CompareVersions(string? a, string? b)
    {
        int[] left = ParseVersionParts(a), right = ParseVersionParts(b);
        int count = System.Math.Max(left.Length, right.Length);
        for (int i = 0; i < count; i++)
        {
            int l = i < left.Length ? left[i] : 0;
            int r = i < right.Length ? right[i] : 0;
            if (l != r) return l < r ? -1 : 1;
        }
        return 0;
    }

    private static int[] ParseVersionParts(string? version)
    {
        string v = NormalizeVersion(version);
        if (v.Length == 0) return Array.Empty<int>();
        string[] tokens = v.Split(new[] { '.', '-', '+', ' ' }, StringSplitOptions.RemoveEmptyEntries);
        var parts = new List<int>(tokens.Length);
        foreach (string token in tokens)
        {
            int end = 0;
            while (end < token.Length && char.IsAsciiDigit(token[end])) end++;
            if (end == 0) { parts.Add(0); continue; }
            parts.Add(int.TryParse(token.AsSpan(0, end), NumberStyles.None, CultureInfo.InvariantCulture, out int parsed) ? parsed : 0);
        }
        return parts.ToArray();
    }
}
