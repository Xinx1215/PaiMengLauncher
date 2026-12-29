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

    public const string DirectWallpaperPageSwitchSettingKey = "WallpaperDirectPageSwitchEnabled";
    private bool _isDirectWallpaperPageSwitchEnabled = true;
    private int _directWallpaperPageSwitchSaveVersion;

    /// <summary>
    /// 开启时跨页壁纸直接显示；关闭时保留原来的滑入淡入过渡。
    /// 默认开启，没有历史设置的旧用户也直接获得无闪烁的切换方式。
    /// </summary>
    public bool IsDirectWallpaperPageSwitchEnabled
    {
        get => _isDirectWallpaperPageSwitchEnabled;
        set
        {
            if (_isDirectWallpaperPageSwitchEnabled == value) return;
            OnPropertyChanging();
            _isDirectWallpaperPageSwitchEnabled = value;
            OnPropertyChanged();
            var saveVersion = Interlocked.Increment(ref _directWallpaperPageSwitchSaveVersion);
            _ = SaveDirectWallpaperPageSwitchAsync(value, saveVersion);
        }
    }

    private async Task LoadDirectWallpaperPageSwitchAsync()
    {
        var direct = true;
        try
        {
            var raw = await _localSettingsService.ReadSettingAsync(DirectWallpaperPageSwitchSettingKey);
            if (raw is bool flag) direct = flag;
            else if (raw != null && bool.TryParse(raw.ToString(), out var parsed)) direct = parsed;
        }
        catch (Exception ex)
        {
            DebugLog.Info("SettingsViewModel.Wallpaper", $"Failed to load direct page switch setting: {ex.Message}");
        }
        if (_isDirectWallpaperPageSwitchEnabled != direct)
        {
            _isDirectWallpaperPageSwitchEnabled = direct;
            OnPropertyChanged(nameof(IsDirectWallpaperPageSwitchEnabled));
        }
        WeakReferenceMessenger.Default.Send(new WallpaperPageTransitionChangedMessage(direct));
    }

    private async Task SaveDirectWallpaperPageSwitchAsync(bool direct, int saveVersion)
    {
        try
        {
            await _localSettingsService.SaveSettingAsync(DirectWallpaperPageSwitchSettingKey, direct);
            if (saveVersion == Volatile.Read(ref _directWallpaperPageSwitchSaveVersion))
            {
                WeakReferenceMessenger.Default.Send(new WallpaperPageTransitionChangedMessage(direct));
            }
        }
        catch (Exception ex)
        {
            DebugLog.Info("SettingsViewModel.Wallpaper", $"Failed to save direct page switch setting: {ex.Message}");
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
