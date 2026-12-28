using CommunityToolkit.Mvvm.Messaging;
using PaiMengLauncher.Helpers;
using PaiMengLauncher.Messages;

namespace PaiMengLauncher.ViewModels;

public partial class SettingsViewModel
{
    public const string WallpaperOnOtherPagesSettingKey = "OfficialWallpaperOnOtherPagesEnabled";
    private bool _isWallpaperOnOtherPagesEnabled;
    private int _wallpaperOnOtherPagesSaveVersion;

    /// <summary>
    /// 在插件设置、壁纸设置等非主页展示当前主页壁纸。默认关闭；
    /// 只改变全局覆盖层的展示范围，不修改壁纸文件、轮播或透明样式。
    /// </summary>
    public bool IsWallpaperOnOtherPagesEnabled
    {
        get => _isWallpaperOnOtherPagesEnabled;
        set
        {
            if (_isWallpaperOnOtherPagesEnabled == value) return;
            OnPropertyChanging();
            _isWallpaperOnOtherPagesEnabled = value;
            OnPropertyChanged();
            var saveVersion = Interlocked.Increment(ref _wallpaperOnOtherPagesSaveVersion);
            _ = SaveWallpaperOnOtherPagesAsync(value, saveVersion);
        }
    }

    private async Task LoadWallpaperOnOtherPagesAsync()
    {
        var raw = await _localSettingsService.ReadSettingAsync(WallpaperOnOtherPagesSettingKey);
        var enabled = raw is bool flag
            ? flag
            : raw != null && bool.TryParse(raw.ToString(), out var parsed) && parsed;
        if (_isWallpaperOnOtherPagesEnabled != enabled)
        {
            _isWallpaperOnOtherPagesEnabled = enabled;
            OnPropertyChanged(nameof(IsWallpaperOnOtherPagesEnabled));
        }
        // 首次启动用数据库中的值初始化主窗口；没有记录时保持默认关闭。
        WeakReferenceMessenger.Default.Send(new WallpaperOnOtherPagesChangedMessage(enabled));
    }

    private async Task SaveWallpaperOnOtherPagesAsync(bool enabled, int saveVersion)
    {
        try
        {
            await _localSettingsService.SaveSettingAsync(WallpaperOnOtherPagesSettingKey, enabled);
            // 快速切换时只把最后一次请求广播给已经打开的窗口，避免旧任务晚完成回滚 UI。
            if (saveVersion == Volatile.Read(ref _wallpaperOnOtherPagesSaveVersion))
            {
                WeakReferenceMessenger.Default.Send(new WallpaperOnOtherPagesChangedMessage(enabled));
            }
        }
        catch (Exception ex)
        {
            DebugLog.Info("SettingsViewModel.Wallpaper", $"Failed to save on-other-pages setting: {ex.Message}");
        }
    }

    private bool _isOfficialWallpaperAutoRotateEnabled;

    /// <summary>主页官方壁纸轮播开关，默认关闭。</summary>
    public bool IsOfficialWallpaperAutoRotateEnabled
    {
        get => _isOfficialWallpaperAutoRotateEnabled;
        set
        {
            if (_isOfficialWallpaperAutoRotateEnabled == value) return;
            OnPropertyChanging();
            _isOfficialWallpaperAutoRotateEnabled = value;
            OnPropertyChanged();
            _ = SaveOfficialWallpaperAutoRotateAsync(value);
        }
    }

    private async Task LoadOfficialWallpaperAutoRotateAsync()
    {
        var raw = await _localSettingsService.ReadSettingAsync("OfficialWallpaperAutoRotateEnabled");
        var enabled = raw is bool flag ? flag : raw != null && bool.TryParse(raw.ToString(), out var parsed) && parsed;
        if (_isOfficialWallpaperAutoRotateEnabled != enabled)
        {
            _isOfficialWallpaperAutoRotateEnabled = enabled;
            OnPropertyChanged(nameof(IsOfficialWallpaperAutoRotateEnabled));
        }
    }

    private async Task SaveOfficialWallpaperAutoRotateAsync(bool enabled)
    {
        try
        {
            await _localSettingsService.SaveSettingAsync("OfficialWallpaperAutoRotateEnabled", enabled);
            WeakReferenceMessenger.Default.Send(new BackgroundRefreshMessage());
        }
        catch (Exception ex)
        {
            DebugLog.Info("SettingsViewModel.Wallpaper", $"Failed to save auto-rotate setting: {ex.Message}");
        }
    }
}
