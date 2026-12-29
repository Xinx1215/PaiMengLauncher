/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using PaiMengLauncher.Models.App;

namespace PaiMengLauncher.Services;

/// <summary>
/// Pure parsing and validation rules for GitHub Releases updates. Keeping this
/// independent of WinUI makes every acceptance rule unit-testable.
/// </summary>
public static class GithubReleaseUpdatePolicy
{
    public const string RepositoryOwner = "Xinx1215";
    public const string RepositoryName = "PaiMengLauncher";
    public const string OfficialRepositoryUrl = "https://github.com/Xinx1215/PaiMengLauncher";
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/Xinx1215/PaiMengLauncher/releases/latest";
    public const long MaxInstallerBytes = 512L * 1024 * 1024;

    private static readonly Regex StableVersionPattern = new(
        @"^[vV]?(?<major>[0-9]{1,9})\.(?<minor>[0-9]{1,9})(?:\.(?<build>[0-9]{1,9}))?(?:\.(?<revision>[0-9]{1,9}))?$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex Sha256Pattern = new(
        @"^sha256:(?<hash>[0-9a-fA-F]{64})$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex FileVersionPattern = new(
        @"(?<![0-9])[vV]?(?<version>[0-9]+(?:\.[0-9]+){1,3})(?![0-9])",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// Parses a stable, numeric release tag. Pre-release suffixes and build
    /// metadata are intentionally rejected: only formal releases may update users.
    /// </summary>
    public static bool TryParseStableVersion(string? value, out Version version)
    {
        version = new Version(0, 0, 0, 0);
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var match = StableVersionPattern.Match(value.Trim());
        if (!match.Success ||
            !int.TryParse(match.Groups["major"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var major) ||
            !int.TryParse(match.Groups["minor"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var minor))
            return false;

        var build = 0;
        var revision = 0;
        if (match.Groups["build"].Success &&
            !int.TryParse(match.Groups["build"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out build))
            return false;
        if (match.Groups["revision"].Success &&
            !int.TryParse(match.Groups["revision"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out revision))
            return false;

        try
        {
            version = new Version(major, minor, build, revision);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    public static bool IsNewerVersion(string candidateVersion, string currentVersion)
    {
        return TryParseStableVersion(candidateVersion, out var candidate) &&
               TryParseStableVersion(currentVersion, out var current) &&
               candidate > current;
    }

    public static string FormatVersion(Version version) => version.ToString(4);

    /// <summary>
    /// Parses the JSON returned by /releases/latest and chooses exactly one
    /// installer asset from the official repository. Invalid or ambiguous data
    /// fails closed instead of prompting with an untrusted installer.
    /// </summary>
    public static GithubReleaseUpdate ParseLatestRelease(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new InvalidDataException("GitHub returned an empty release response.");

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("GitHub release response is not a JSON object.");

            if (GetBoolean(root, "draft") || GetBoolean(root, "prerelease"))
                throw new InvalidDataException("GitHub returned a draft or pre-release instead of a stable release.");

            var tag = GetString(root, "tag_name").Trim();
            if (!TryParseStableVersion(tag, out var parsedVersion))
                throw new InvalidDataException("GitHub release tag is not a stable numeric version.");
            var version = FormatVersion(parsedVersion);

            var releasePageUrl = GetString(root, "html_url").Trim();
            if (!IsTrustedReleasePageUrl(releasePageUrl))
                throw new InvalidDataException("GitHub release page URL is outside the official repository.");

            if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("GitHub release has no asset list.");

            string releaseName = string.Empty;
            var releaseNotes = string.Empty;
            DateTimeOffset? publishedAt = null;
            var candidates = new List<GithubReleaseUpdate>();

            foreach (var asset in assets.EnumerateArray())
            {
                if (asset.ValueKind != JsonValueKind.Object)
                    continue;

                var name = GetString(asset, "name").Trim();
                if (!IsInstallerFileName(name, version))
                    continue;

                var size = GetInt64(asset, "size");
                if (!IsValidInstallerSize(size))
                    continue;

                if (!TryGetSha256(asset, out var sha256))
                    continue;

                var downloadUrl = GetString(asset, "browser_download_url").Trim();
                if (!IsTrustedDownloadUrl(downloadUrl, name))
                    continue;

                var score = ScoreInstallerName(name, version);
                candidates.Add(new GithubReleaseUpdate
                {
                    Tag = tag,
                    Version = version,
                    ReleaseName = releaseName,
                    ReleaseNotes = releaseNotes,
                    ReleasePageUrl = releasePageUrl,
                    InstallerName = name,
                    DownloadUrl = downloadUrl,
                    Sha256 = sha256,
                    InstallerSize = size,
                    PublishedAt = publishedAt
                });
            }

            if (candidates.Count == 0)
                throw new InvalidDataException("GitHub release does not contain a verifiable installer with a SHA-256 digest.");

            // Populate the common release metadata after selection so all asset
            // records carry the same notes without repeatedly reading the root.
            releaseName = GetString(root, "name").Trim();
            releaseNotes = GetString(root, "body");
            if (DateTimeOffset.TryParse(GetString(root, "published_at"), CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out var parsedPublishedAt))
                publishedAt = parsedPublishedAt;

            var selected = candidates
                .OrderByDescending(c => ScoreInstallerName(c.InstallerName, version))
                .ThenBy(c => c.InstallerName, StringComparer.OrdinalIgnoreCase)
                .First();
            selected = new GithubReleaseUpdate
            {
                Tag = selected.Tag,
                Version = selected.Version,
                ReleaseName = releaseName,
                ReleaseNotes = releaseNotes,
                ReleasePageUrl = selected.ReleasePageUrl,
                InstallerName = selected.InstallerName,
                DownloadUrl = selected.DownloadUrl,
                Sha256 = selected.Sha256,
                InstallerSize = selected.InstallerSize,
                PublishedAt = publishedAt
            };
            ValidateUpdate(selected);
            return selected;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("GitHub release response is not valid JSON.", ex);
        }
    }

    public static void ValidateUpdate(GithubReleaseUpdate update)
    {
        ArgumentNullException.ThrowIfNull(update);

        if (!TryParseStableVersion(update.Version, out var version) ||
            !string.Equals(FormatVersion(version), update.Version, StringComparison.Ordinal))
            throw new InvalidDataException("Update version is invalid.");

        if (!IsInstallerFileName(update.InstallerName, update.Version))
            throw new InvalidDataException("Update installer name is invalid.");

        if (!IsValidInstallerSize(update.InstallerSize))
            throw new InvalidDataException("Update installer size is invalid.");

        if (!Sha256Pattern.IsMatch("sha256:" + update.Sha256))
            throw new InvalidDataException("Update SHA-256 digest is invalid.");

        if (!IsTrustedDownloadUrl(update.DownloadUrl, update.InstallerName))
            throw new InvalidDataException("Update download URL is outside the official repository.");

        if (!IsTrustedReleasePageUrl(update.ReleasePageUrl))
            throw new InvalidDataException("Update release page URL is outside the official repository.");
    }

    public static bool IsInstallerFileName(string name, string releaseVersion)
    {
        if (string.IsNullOrWhiteSpace(name) || name != Path.GetFileName(name) ||
            name.IndexOfAny(['/', '\\', '\0']) >= 0 ||
            !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return false;

        if (!name.Contains("setup", StringComparison.OrdinalIgnoreCase) &&
            !name.Contains("安装器", StringComparison.Ordinal))
            return false;

        var mentionedVersions = FileVersionPattern.Matches(name)
            .Select(match => match.Groups["version"].Value)
            .ToList();
        if (mentionedVersions.Count == 0)
            return true;

        return mentionedVersions.Any(candidate =>
            TryParseStableVersion(candidate, out var parsed) &&
            string.Equals(FormatVersion(parsed), releaseVersion, StringComparison.Ordinal));
    }

    public static bool IsValidInstallerSize(long size) => size > 0 && size <= MaxInstallerBytes;

    public static bool IsTrustedDownloadUrl(string url, string expectedFileName)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase) ||
            uri.IsDefaultPort == false)
            return false;

        var expectedPrefix = $"/{RepositoryOwner}/{RepositoryName}/releases/download/";
        if (!uri.AbsolutePath.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase))
            return false;

        var lastSegment = Uri.UnescapeDataString(uri.Segments.LastOrDefault() ?? string.Empty);
        return string.Equals(lastSegment, expectedFileName, StringComparison.Ordinal);
    }

    private static bool IsTrustedReleasePageUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase) ||
            uri.IsDefaultPort == false)
            return false;

        var expectedPrefix = $"/{RepositoryOwner}/{RepositoryName}/releases/tag/";
        return uri.AbsolutePath.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase);
    }

    private static int ScoreInstallerName(string name, string version)
    {
        var score = 0;
        if (name.Contains(version, StringComparison.Ordinal))
            score += 4;
        if (name.StartsWith("PaiMeng_Setup_", StringComparison.OrdinalIgnoreCase))
            score += 3;
        else if (name.StartsWith("PaiMengLauncher_Setup_", StringComparison.OrdinalIgnoreCase))
            score += 2;
        if (name.Contains("安装器", StringComparison.Ordinal))
            score += 1;
        return score;
    }

    private static bool TryGetSha256(JsonElement asset, out string sha256)
    {
        sha256 = string.Empty;
        if (!asset.TryGetProperty("digest", out var digestElement) || digestElement.ValueKind != JsonValueKind.String)
            return false;

        var match = Sha256Pattern.Match(digestElement.GetString()?.Trim() ?? string.Empty);
        if (!match.Success)
            return false;

        sha256 = match.Groups["hash"].Value.ToLowerInvariant();
        return true;
    }

    private static string GetString(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString() ?? string.Empty
            : string.Empty;
    }

    private static bool GetBoolean(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.True;
    }

    private static long GetInt64(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out var property) &&
               property.ValueKind == JsonValueKind.Number && property.TryGetInt64(out var value)
            ? value
            : 0;
    }
}
