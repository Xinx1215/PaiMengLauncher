/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using PaiMengLauncher.Contracts.Services;
using PaiMengLauncher.Helpers;

namespace PaiMengLauncher.Services;

/// <summary>
/// Offline update policy. This build ships without an updater and never polls a server.
/// Keep the service contract so the rest of the application can report the state safely.
/// </summary>
public sealed class UpdateService : IUpdateService
{
    public UpdateService(ILocalSettingsService localSettingsService, IDevBuildDetectionService devBuildDetectionService)
    {
        // Dependencies are retained for DI compatibility; no HTTP client is created.
    }

    public Task<UpdateCheckResult> CheckUpdateAsync()
        => Task.FromResult(new UpdateCheckResult { ShouldShowUpdate = false });

    public Task<UpdateProbeResult> ProbeUpdateAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new UpdateProbeResult
        {
            Succeeded = false,
            CurrentVersion = AppVersionHelper.NumericVersion,
            IsPreviewBuild = AppVersionHelper.IsPreviewBuild,
            HasUpdate = false,
            HasPreviewUpdate = false,
            Message = "UpdateService_Unreachable".GetLocalized()
        });
    }

    public Task<string> GetUpdateAnnouncementUrlAsync()
        => Task.FromResult(string.Empty);
}
