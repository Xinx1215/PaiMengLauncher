/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

namespace Updater;

public static class ApiEndpoints
{
    // Dormant legacy updater project: all upstream endpoints are loopback-only.
    public const string UpdateJsonUrl = "http://127.0.0.1:9/offline/Update.json";
    public const string UpdateJsonFallbackUrl = "http://127.0.0.1:9/offline/Update.json";

    public const string GithubApiBase = "https://api.github.com";
    public const string GithubWebBase = "https://github.com";
    public const string GithubRepository = "offline/unavailable";
    public const string GithubTagsUrl = GithubApiBase + "/repos/" + GithubRepository + "/tags?per_page=100";

    public const string NodeBaseUrl = "http://127.0.0.1:9";
    public const string NodeStatusUrl = NodeBaseUrl + "/api/status";
    public const string NodeSwitchUrl = "http://127.0.0.1:9/offline/DownloadNode.json";
    public const string R2BaseUrl = "http://127.0.0.1:9/offline";

    public const string TestFileUrl = "http://127.0.0.1:9/offline/test.html";
    public const string DownloadPageUrl = "http://127.0.0.1:9/offline";
    public const string DownloadPagePassword = "6hnh";

    public static string GetInstallerFileName(string version) => $"PaiMengLauncher_Setup_v{version}.exe";

    public static string GetLatestReleaseDownloadUrl(string fileName) =>
        $"http://127.0.0.1:9/offline/{fileName}";

    public static string GetReleaseByTagUrl(string tagName) =>
        $"http://127.0.0.1:9/offline/releases/{Uri.EscapeDataString(tagName)}";

    public static string GetR2InstallerUrl(string version) =>
        $"{R2BaseUrl}/{GetInstallerFileName(version)}";

    public static string GetNodeDownloadUrl(string downloadPath) =>
        downloadPath.StartsWith("http", StringComparison.OrdinalIgnoreCase)
            ? downloadPath
            : $"{NodeBaseUrl}/{(downloadPath.StartsWith('/') ? downloadPath.Substring(1) : downloadPath)}";

    public static string GetMirrorUrl(string domain, string targetUrl) => $"http://127.0.0.1:9/offline/{targetUrl}";
}
