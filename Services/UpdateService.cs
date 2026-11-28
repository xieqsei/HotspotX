using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace XHotspot.Services;

/// <summary>GitHub 上的最新发行版信息。</summary>
internal sealed record UpdateInfo(string Version, string ReleaseUrl, string? InstallerUrl);

/// <summary>
/// 通过 GitHub Releases API 检查更新（公开仓库，无需令牌）。
/// 只读取 latest 正式发行版，不参与预发布。
/// </summary>
internal static class UpdateService
{
    public const string RepoOwner = "xieqsei";
    public const string RepoName = "HotspotX";
    public const string RepoUrl = "https://github.com/xieqsei/HotspotX";
    public const string ReleasesUrl = "https://github.com/xieqsei/HotspotX/releases";

    private static readonly HttpClient DirectClient = CreateClient(useSystemProxy: false);
    private static readonly HttpClient ProxyClient = CreateClient(useSystemProxy: true);

    private static HttpClient CreateClient(bool useSystemProxy)
    {
        var handler = new HttpClientHandler();
        if (!useSystemProxy)
        {
            // 先直连：部分代理（如本机 VPN/Clash）会把 api.github.com 拦成 403，
            // 直连通常可用；直连失败时再回退到系统代理。
            handler.UseProxy = false;
            handler.Proxy = null;
        }

        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("HotspotX-Updater/1.0");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    /// <summary>获取最新正式版信息；网络或解析失败时抛出异常，由调用方提示。</summary>
    public static async Task<UpdateInfo> GetLatestAsync(CancellationToken ct = default)
    {
        Exception? directError = null;
        try
        {
            return await FetchAsync(DirectClient, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            directError = ex;
        }

        try
        {
            return await FetchAsync(ProxyClient, ct).ConfigureAwait(false);
        }
        catch (Exception proxyError)
        {
            // 最后回退：releases/latest 会 302 到 /releases/tag/vX.Y.Z，
            // 这条路不消耗 GitHub API 配额，可绕开限流。
            try
            {
                return await FetchFromRedirectAsync(DirectClient, ct).ConfigureAwait(false);
            }
            catch (Exception redirectError)
            {
                Diagnostics.Log.Write(
                    $"update-check failed: direct={directError.Message} | proxy={proxyError.Message} | redirect={redirectError.Message}");
                throw;
            }
        }
    }

    private static async Task<UpdateInfo> FetchFromRedirectAsync(HttpClient client, CancellationToken ct)
    {
        using var response = await client
            .GetAsync($"{RepoUrl}/releases/latest", HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var finalUrl = response.RequestMessage?.RequestUri?.ToString() ?? string.Empty;
        const string marker = "/releases/tag/";
        var index = finalUrl.IndexOf(marker, StringComparison.Ordinal);
        if (index < 0) throw new InvalidOperationException("release tag not found");

        var tag = Uri.UnescapeDataString(finalUrl[(index + marker.Length)..]).Trim('/');
        if (string.IsNullOrWhiteSpace(tag)) throw new InvalidOperationException("release tag empty");

        return new UpdateInfo(tag.TrimStart('v', 'V'), ReleasesUrl, null);
    }

    private static async Task<UpdateInfo> FetchAsync(HttpClient client, CancellationToken ct)
    {
        var url = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";
        var json = await client.GetStringAsync(url, ct).ConfigureAwait(false);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var tag = root.TryGetProperty("tag_name", out var tagElement) ? tagElement.GetString() : null;
        if (string.IsNullOrWhiteSpace(tag))
            throw new InvalidOperationException("release tag missing");

        var releaseUrl = root.TryGetProperty("html_url", out var urlElement) && urlElement.GetString() is { Length: > 0 } html
            ? html
            : ReleasesUrl;

        string? installerUrl = null;
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var nameElement) ? nameElement.GetString() : null;
                if (name is null || !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;

                installerUrl = asset.TryGetProperty("browser_download_url", out var downloadElement)
                    ? downloadElement.GetString()
                    : null;
                if (!string.IsNullOrWhiteSpace(installerUrl)) break;
            }
        }

        return new UpdateInfo(tag.TrimStart('v', 'V'), releaseUrl, installerUrl);
    }

    /// <summary>判断 latest 是否比 current 新。</summary>
    public static bool IsNewer(string current, string latest)
        => Version.TryParse(latest, out var latestVersion) &&
           Version.TryParse(current, out var currentVersion) &&
           latestVersion > currentVersion;
}
