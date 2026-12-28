/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using CommunityToolkit.Mvvm.ComponentModel;
using PaiMengLauncher.Models.GameAnnouncement;
using PaiMengLauncher.Services;

namespace PaiMengLauncher.ViewModels;

public partial class SettingsViewModel
{
    #region 游戏公告

    [ObservableProperty] private AnnouncementViewMode _announcementViewMode = AnnouncementViewMode.New;

    partial void OnAnnouncementViewModeChanged(AnnouncementViewMode value)
    {
        if (_isInitializing) return;
        _ = _localSettingsService.SaveSettingAsync(LocalSettingsService.AnnouncementViewModeKey, value.ToString());
    }

    #endregion

    #region 启动器公告

    [ObservableProperty] private bool _isSuppressAnnouncementInGameEnabled = true;

    partial void OnIsSuppressAnnouncementInGameEnabledChanged(bool value)
    {
        if (_isInitializing) return;
        _ = _localSettingsService.SaveSettingAsync(LocalSettingsService.SuppressAnnouncementInGameKey, value);
    }

    #endregion
}