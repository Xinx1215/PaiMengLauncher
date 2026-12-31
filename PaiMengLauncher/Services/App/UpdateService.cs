/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Net;
using PaiMengLauncher.Contracts.Services;
using PaiMengLauncher.Helpers;
using PaiMengLauncher.Models.App;

namespace PaiMengLauncher.Services;

/// <summary>
/// Checks the official public GitHub repository for a newer formal release and
/// downloads its verified installer. Network failures are quiet and never block
/// launcher startup.
/// </summary>
public sealed class UpdateService : IUpdateService, IDisposable
{
    private readonly HttpClient _apiClient;
    private readonly HttpClient _downloadClient;
    private readonly HttpClient _directApiClient;
    private readonly HttpClient _directDownloadClient;
    private readonly GithubReleaseClient _githubClient;
    private readonly IDevBuildDetectionService _devBuildDetectionService;

    public UpdateService(ILocalSettingsService localSettingsService, IDevBuildDetectionService devBuildDetectionService)
    {
        // Retained for DI compatibility. Update checks do not depend on user settings.
        _ = localSettingsService;
        _devBuildDetectionService = devBuildDetectionService;

        var apiHandler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            ConnectTimeout = TimeSpan.FromSeconds(8),
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate |
                                     DecompressionMethods.Brotli
        };
        _apiClient = new HttpClient(apiHandler)
        {
            Timeout = TimeSpan.FromSeconds(15)
        };

        var downloadHandler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            ConnectTimeout = TimeSpan.FromSeconds(15),
            AutomaticDecompression = DecompressionMethods.None
        };
        _downloadClient = new HttpClient(downloadHandler)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };

        // A system proxy is preferred (it may be required for the user's network).
        // Direct connections are a fallback for shared proxy rate limits and for
        // proxies that drop long-running release downloads.
        var directApiHandler = new SocketsHttpHandler
        {
            UseProxy = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            ConnectTimeout = TimeSpan.FromSeconds(8),
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate |
                                     DecompressionMethods.Brotli
        };
        _directApiClient = new HttpClient(directApiHandler)
        {
            Timeout = TimeSpan.FromSeconds(15)
        };
        var directDownloadHandler = new SocketsHttpHandler
        {
            UseProxy = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            ConnectTimeout = TimeSpan.FromSeconds(15),
            AutomaticDecompression = DecompressionMethods.None
        };
        _directDownloadClient = new HttpClient(directDownloadHandler)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };

        _githubClient = new GithubReleaseClient(
            _apiClient,
            _downloadClient,
            $"PaiMengLauncher/{AppVersionHelper.NumericVersion}",
            fallbackApiClient: _directApiClient,
            fallbackDownloadClient: _directDownloadClient,
            diagnostic: message => DebugLog.Info("GithubReleaseClient", message));
    }

    public async Task<UpdateCheckResult> CheckUpdateAsync()
    {
        var (probe, availableOffer) = await FetchUpdateAsync().ConfigureAwait(false);
        var offer = probe.Succeeded && probe.HasUpdate ? availableOffer : null;
        return new UpdateCheckResult
        {
            ShouldShowUpdate = offer != null,
            IsPreview = false,
            IsDevBuild = probe.IsDevBuild,
            ServerVersion = probe.ServerVersion,
            UpdateInfoUrl = probe.UpdateInfoUrl,
            AvailableUpdate = offer
        };
    }

    public async Task<UpdateProbeResult> ProbeUpdateAsync(CancellationToken cancellationToken = default)
        => (await FetchUpdateAsync(cancellationToken).ConfigureAwait(false)).Probe;

    private async Task<(UpdateProbeResult Probe, GithubReleaseUpdate? Offer)> FetchUpdateAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var currentVersion = AppVersionHelper.NumericVersion;
        var result = new UpdateProbeResult
        {
            CurrentVersion = currentVersion,
            IsDevBuild = _devBuildDetectionService.IsDevBuild,
            IsPreviewBuild = AppVersionHelper.IsPreviewBuild
        };

        try
        {
            var offer = await _githubClient.FetchLatestReleaseAsync(cancellationToken).ConfigureAwait(false);
            result.Succeeded = true;
            result.ServerVersion = offer.Version;
            result.UpdateInfoUrl = offer.ReleasePageUrl;

            if (!GithubReleaseUpdatePolicy.IsNewerVersion(offer.Version, currentVersion))
            {
                result.HasUpdate = false;
                result.Message = "UpdateService_UpToDate".GetLocalized();
                return (result, null);
            }

            result.HasUpdate = true;
            result.Message = "UpdateService_NewVersionFound".GetLocalized();
            return (result, offer);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException
                                       or InvalidDataException or System.Text.Json.JsonException)
        {
            DebugLog.Info("UpdateService", $"GitHub update check skipped: {ex.Message}");
            result.Succeeded = false;
            result.HasUpdate = false;
            result.HasPreviewUpdate = false;
            result.Message = "UpdateService_Unreachable".GetLocalized();
            return (result, null);
        }
    }

    public Task<string> GetUpdateAnnouncementUrlAsync()
        => Task.FromResult(string.Empty);

    public Task<string> DownloadUpdateAsync(GithubReleaseUpdate update, IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        var directory = Path.Combine(AppPaths.CacheDir, "Updates");
        return _githubClient.DownloadInstallerAsync(update, directory, progress, cancellationToken);
    }

    public void Dispose()
    {
        _apiClient.Dispose();
        _downloadClient.Dispose();
        _directApiClient.Dispose();
        _directDownloadClient.Dispose();
    }
}
