// Phoenix VPN for Windows — in-app update check (like Phoenix VPN).
// Checks the latest GitHub release tag against the running version.
// Shows an update only when a NEWER version exists — never prompts for
// the official WireGuard app's updates (that app is not bundled).

using System.Text.Json;

namespace PhoenixVpnWindows.Core;

public sealed record UpdateInfo(string Version, string DownloadUrl);

public static class UpdateChecker
{
    public const string Repo = "tugyix05/Phoenix-VPN-Windows";
    public const string LatestReleaseUrl =
        "https://api.github.com/repos/tugyix05/Phoenix-VPN-Windows/releases/latest";

    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(15),
    };

    static UpdateChecker()
    {
        // GitHub API requires a User-Agent.
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("PhoenixVpnWindows");
    }

    /// <summary>
    /// Returns the latest release when it is NEWER than currentVersion
    /// (e.g. current "1.0.0", latest tag "v1.1.0"), else null.
    /// Returns null on any failure (no network, rate-limited, no releases).
    /// </summary>
    public static async Task<UpdateInfo?> CheckAsync(
        string currentVersion, CancellationToken ct = default)
    {
        try
        {
            var json = await Http.GetStringAsync(LatestReleaseUrl, ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("tag_name", out var tagEl) ||
                tagEl.ValueKind != JsonValueKind.String)
            {
                return null;
            }
            var tag = tagEl.GetString()!.TrimStart('v', 'V');
            if (!TryParseVersion(tag, out var latest) ||
                !TryParseVersion(currentVersion, out var current))
            {
                return null;
            }
            if (latest <= current)
                return null;

            var url = root.TryGetProperty("html_url", out var urlEl) &&
                      urlEl.ValueKind == JsonValueKind.String
                ? urlEl.GetString()!
                : $"https://github.com/{Repo}/releases/latest";
            return new UpdateInfo(tag, url);
        }
        catch
        {
            return null;
        }
    }

    private static bool TryParseVersion(string s, out Version v)
    {
        // Accept "1.0", "1.0.0", "1.0.0.0" — pad to 4 parts.
        var parts = s.Split('.');
        while (parts.Length < 4)
        {
            s += ".0";
            parts = s.Split('.');
        }
        return Version.TryParse(s, out v!);
    }
}
