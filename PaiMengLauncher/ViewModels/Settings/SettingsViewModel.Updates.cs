/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Diagnostics;
using CommunityToolkit.Mvvm.Messaging;
using PaiMengLauncher.Helpers;
using PaiMengLauncher.Messages;
using PaiMengLauncher.Services.PluginMirror;

namespace PaiMengLauncher.ViewModels;

public partial class SettingsViewModel
{
    #region 更新与公告

    partial void OnIsUseThirdPartyCDNEnabledChanged(bool value)
    {
        if (_isInitializing) return;
        _ = _localSettingsService.SaveSettingAsync("IsUseThirdPartyCDNEnabled", value);
    }

    partial void OnIsPreviewUpdateAnnouncementEnabledChanged(bool value)
    {
        if (_isInitializing) return;
        _ = _localSettingsService.SaveSettingAsync("IsPreviewUpdateAnnouncementEnabled", value);
    }

    partial void OnIsPluginMirrorAccelerationEnabledChanged(bool value)
    {
        if (_isInitializing) return;
        _ = _localSettingsService.SaveSettingAsync(PluginMirrorDownloadService.SettingKey, value);
    }

    private void CheckUpdate()
    {
        LaunchUpdater();
    }

    private void CheckPreviewUpdate()
    {
        LaunchUpdater(isPreview: true);
    }

    private void CheckRollback()
    {
        LaunchUpdater(rollback: true);
    }

    private void LaunchUpdater(bool isPreview = false, bool rollback = false)
    {
        // Offline build: never spawn an external updater, even if an old Updater folder exists.
        WeakReferenceMessenger.Default.Send(new NotificationMessage(
            "UpdateService_OfflineDisabled".GetLocalized(),
            GetVersionDescription(),
            NotificationType.Information,
            6000));
    }

    private static string GetVersionDescription()
    {
        return $"PaiMengLauncher - {AppVersionHelper.FullVersion}";
    }

    #endregion
}
