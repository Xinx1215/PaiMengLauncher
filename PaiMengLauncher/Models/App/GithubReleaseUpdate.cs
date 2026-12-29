/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

namespace PaiMengLauncher.Models.App;

/// <summary>
/// A verified update offer built from the GitHub Releases API.
/// The SHA-256 digest is mandatory so the downloaded installer can be checked
/// against the exact asset published in the repository.
/// </summary>
public sealed class GithubReleaseUpdate
{
    public string Tag { get; init; } = string.Empty;

    public string Version { get; init; } = string.Empty;

    public string ReleaseName { get; init; } = string.Empty;

    public string ReleaseNotes { get; init; } = string.Empty;

    public string ReleasePageUrl { get; init; } = string.Empty;

    public string InstallerName { get; init; } = string.Empty;

    public string DownloadUrl { get; init; } = string.Empty;

    public string Sha256 { get; init; } = string.Empty;

    public long InstallerSize { get; init; }

    public DateTimeOffset? PublishedAt { get; init; }
}
