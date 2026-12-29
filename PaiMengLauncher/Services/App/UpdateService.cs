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
    private readonly GithubReleaseClient _githubClient;
    private readonly IDevBuildDetectionService _devBuildDetectionService;
    private GithubReleaseUpdate? _latestOffer;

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

        _githubClient = new GithubReleaseClient(
            _apiClient,
            _downloadClient,
            $"PaiMengLauncher/{AppVersionHelper.NumericVersion}");
    }

    public async Task<UpdateCheckResult> CheckUpdateAsync()
    {
        var probe = await ProbeUpdateAsync().ConfigureAwait(false);
        var offer = probe.Succeeded && probe.HasUpdate ? _latestOffer : null;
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
                _latestOffer = null;
                result.HasUpdate = false;
                result.Message = "UpdateService_UpToDate".GetLocalized();
                return result;
            }

            _latestOffer = offer;
            result.HasUpdate = true;
            result.Message = "UpdateService_NewVersionFound".GetLocalized();
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException
                                       or InvalidDataException or System.Text.Json.JsonException)
        {
            _latestOffer = null;
            DebugLog.Info("UpdateService", $"GitHub update check skipped: {ex.Message}");
            result.Succeeded = false;
            result.HasUpdate = false;
            result.HasPreviewUpdate = false;
            result.Message = "UpdateService_Unreachable".GetLocalized();
            return result;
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
    }
}
