/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using CommunityToolkit.Mvvm.Messaging;
using PaiMengLauncher.Contracts.Services;
using PaiMengLauncher.Helpers;
using PaiMengLauncher.Messages;
using PaiMengLauncher.Models;
using PaiMengLauncher.Services;
using PaiMengLauncher.Services.Background;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

namespace PaiMengLauncher.Views;

public sealed partial class MainPage
{
    private sealed record OfficialWallpaper(string ImageUri, string Title, string Subtitle);

    private const string OfficialAutoRotateKey = "OfficialWallpaperAutoRotateEnabled";
    private const string CustomBackgroundPathKey = "CustomBackgroundPath";

    private static readonly OfficialWallpaper[] OfficialWallpapers =
    {
        new("ms-appx:///Assets/Official/hero-1.jpg", "极夜初晓时", "原神 7.3 · 官方版本壁纸"),
        new("ms-appx:///Assets/Official/hero-2.jpg", "奉星执仪", "原神 7.3 · 官方版本壁纸"),
        new("ms-appx:///Assets/Official/hero-3.jpg", "她所眷爱的世界", "原神 7.3 · 官方版本壁纸"),
        new("ms-appx:///Assets/Official/hero-4.jpg", "奇域秘藏", "千星奇域 · 巧阵角弈官方壁纸")
    };

    private DispatcherQueueTimer? _officialHeroTimer;
    private Storyboard? _officialFadeStoryboard;
    private int _officialWallpaperIndex = -1;
    private int _officialHeroTopLayer;
    private int _officialHeroTopZ = 1;
    private bool _officialHeroAutoRotateEnabled;
    private bool _officialHeroShowsCustom;
    private string _officialHeroDisplayedUri = string.Empty;
    private int _officialHeroPreferenceRequest;
    private int _officialHeroDisplayRequest;
    private string _officialHeroImageStyle = string.Empty;
    private BackgroundImageQuality _officialHeroQuality = BackgroundImageQuality.High;
    private bool _officialHeroUseAntialias;
    private double _officialHeroImageOpacity = 1.0;

    /// <summary>在 InitializeComponent 之后准备主页壁纸，轮播默认暂停。</summary>
    private void InitializeOfficialHero()
    {
        _officialHeroTimer = DispatcherQueue.CreateTimer();
        _officialHeroTimer.Interval = TimeSpan.FromSeconds(12);
        _officialHeroTimer.IsRepeating = true;
        _officialHeroTimer.Tick += OfficialHeroTimer_Tick;

        Loaded += OfficialHero_Loaded;
        Unloaded += OfficialHero_Unloaded;
        WeakReferenceMessenger.Default.Register<BackgroundRefreshMessage>(this, (recipient, message) =>
        {
            if (recipient is MainPage page)
            {
                page.DispatcherQueue.TryEnqueue(() => _ = page.RefreshHeroPreferencesAsync());
            }
        });
        WeakReferenceMessenger.Default.Register<BackgroundImageOpacityChangedMessage>(this, (recipient, message) =>
        {
            if (recipient is MainPage page)
            {
                page.DispatcherQueue.TryEnqueue(() => page.ApplyOfficialHeroImageOpacity(message.Value));
            }
        });

        // 首帧直接显示第一张官方原画；Load 完成后再应用用户选定的背景。
        _ = ShowOfficialWallpaperAsync(0, animate: false, forceRefresh: true);
    }

    private void OfficialHero_Loaded(object sender, RoutedEventArgs e)
    {
        _ = RefreshHeroPreferencesAsync();
    }

    private void OfficialHero_Unloaded(object sender, RoutedEventArgs e)
    {
        _officialHeroTimer?.Stop();
    }

    private async Task RefreshHeroPreferencesAsync()
    {
        var preferenceRequest = ++_officialHeroPreferenceRequest;
        try
        {
            var settings = App.GetService<ILocalSettingsService>();
            var autoRotate = await settings.ReadSettingAsync(OfficialAutoRotateKey);
            var random = await settings.ReadSettingAsync("IsRandomBackgroundEnabled");
            var bing = await settings.ReadSettingAsync("IsBingBackgroundEnabled");
            var slideshow = await settings.ReadSettingAsync("IsBackgroundSlideshowEnabled");
            var sourceEnabled = await settings.ReadSettingAsync(LocalSettingsService.IsBackgroundEnabledKey);
            var savedPath = (await settings.ReadSettingAsync(CustomBackgroundPathKey))?.ToString();
            var opacityValue = await settings.ReadSettingAsync("GlobalBackgroundImageOpacity");
            var savedOpacity = double.TryParse(opacityValue?.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsedOpacity) && double.IsFinite(parsedOpacity)
                ? Math.Clamp(parsedOpacity, 0.0, 1.0)
                : 1.0;

            // 主壁纸直接使用游戏画质偏好和抗锯齿参数。抗锯齿由后台图像管线处理；
            // 关闭时使用系统解码器，并按画质档位限制解码宽度，保持切换流畅。
            var quality = await BackgroundImageQualitySettings.GetEffectiveQualityAsync();
            var antialias = await BackgroundImageAntialiasSettings.GetAsync();
            var useAntialias = antialias.Enabled && antialias.Strength > 0;
            var style = $"{(int)quality}:{useAntialias}:{(useAntialias ? antialias.Strength : 0)}";
            var styleChanged = !string.Equals(_officialHeroImageStyle, style, StringComparison.Ordinal);

            var autoRotateEnabled = IsSettingTrue(autoRotate);

            var useCustom = IsSettingTrue(sourceEnabled)
                            && !IsSettingTrue(slideshow)
                            && !IsSettingTrue(random)
                            && !IsSettingTrue(bing)
                            && IsSupportedLocalImage(savedPath)
                            && File.Exists(savedPath);

            if (preferenceRequest != _officialHeroPreferenceRequest) return;
            _officialHeroAutoRotateEnabled = autoRotateEnabled;
            _officialHeroImageStyle = style;
            _officialHeroQuality = quality;
            _officialHeroUseAntialias = useAntialias;
            ApplyOfficialHeroImageOpacity(savedOpacity);

            if (useCustom)
            {
                await ShowCustomWallpaperAsync(savedPath!, animate: !styleChanged, forceRefresh: styleChanged);
            }
            else if (_officialHeroShowsCustom || _officialWallpaperIndex < 0 || styleChanged)
            {
                var index = Math.Max(0, _officialWallpaperIndex);
                await ShowOfficialWallpaperAsync(index, animate: !styleChanged, forceRefresh: styleChanged);
            }

            if (preferenceRequest == _officialHeroPreferenceRequest)
            {
                UpdateOfficialHeroTimer();
            }
        }
        catch (Exception ex)
        {
            DebugLog.Info("MainPage.OfficialHero", $"Failed to apply wallpaper preferences: {ex.Message}");
            UpdateOfficialHeroTimer();
        }
    }

    private void ApplyOfficialHeroImageOpacity(double value)
    {
        _officialHeroImageOpacity = double.IsFinite(value) ? Math.Clamp(value, 0.0, 1.0) : 1.0;
        if (OfficialHeroLayer != null) OfficialHeroLayer.Opacity = _officialHeroImageOpacity;
    }

    private static bool IsSettingTrue(object? value)
    {
        if (value is bool flag) return flag;
        return value != null && bool.TryParse(value.ToString(), out var parsed) && parsed;
    }

    private static bool IsSupportedLocalImage(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        return Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".bmp" or ".gif" or ".webp";
    }

    private void UpdateOfficialHeroTimer()
    {
        _officialHeroTimer?.Stop();
        if (IsLoaded && _officialHeroAutoRotateEnabled && !_officialHeroShowsCustom && OfficialWallpapers.Length > 1)
        {
            _officialHeroTimer?.Start();
        }
    }

    private async void OfficialHeroTimer_Tick(DispatcherQueueTimer sender, object args)
    {
        if (!IsLoaded || !_officialHeroAutoRotateEnabled || _officialHeroShowsCustom) return;
        var shown = await ShowOfficialWallpaperAsync(
            (_officialWallpaperIndex + 1) % OfficialWallpapers.Length, animate: true, forceRefresh: false);
        // ShowOfficialWallpaperAsync stops the timer before decoding. Re-arm it
        // only if this display request is still current and rotation is allowed.
        if (shown && IsLoaded && _officialHeroAutoRotateEnabled && !_officialHeroShowsCustom)
            UpdateOfficialHeroTimer();
    }

    private async void OfficialWallpaperChoice_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag } && int.TryParse(tag, out var requested))
        {
            ++_officialHeroPreferenceRequest;
            await ShowOfficialWallpaperAsync(requested, animate: true, forceRefresh: false);

            // 选择官方原画即退出本地自定义背景；自动轮播状态由设置页的开关决定。
            try
            {
                var settings = App.GetService<ILocalSettingsService>();
                await settings.SaveSettingAsync(LocalSettingsService.IsBackgroundEnabledKey, false);
                WeakReferenceMessenger.Default.Send(new BackgroundRefreshMessage());
            }
            catch (Exception ex)
            {
                DebugLog.Info("MainPage.OfficialHero", $"Failed to save official wallpaper choice: {ex.Message}");
            }

            UpdateOfficialHeroTimer();
        }
    }

    private async void PickCustomWallpaper_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = App.GetService<IFilePickerService>();
            var path = await picker.PickImageOrVideoAsync();
            if (string.IsNullOrWhiteSpace(path) || !IsSupportedLocalImage(path)) return;

            var settings = App.GetService<ILocalSettingsService>();
            await settings.SaveSettingAsync(CustomBackgroundPathKey, path);
            await settings.SaveSettingAsync("IsRandomBackgroundEnabled", false);
            await settings.SaveSettingAsync("IsBingBackgroundEnabled", false);
            await settings.SaveSettingAsync("IsBackgroundSlideshowEnabled", false);
            await settings.SaveSettingAsync(LocalSettingsService.IsBackgroundEnabledKey, true);

            ++_officialHeroPreferenceRequest;
            await ShowCustomWallpaperAsync(path, animate: true);
            UpdateOfficialHeroTimer();
            WeakReferenceMessenger.Default.Send(new BackgroundRefreshMessage());
            BackgroundFlyout.Hide();
        }
        catch (Exception ex)
        {
            DebugLog.Info("MainPage.OfficialHero", $"Failed to choose local wallpaper: {ex.Message}");
        }
    }

    private async Task<bool> ShowCustomWallpaperAsync(string path, bool animate, bool forceRefresh = false)
    {
        if (!IsSupportedLocalImage(path) || !File.Exists(path)) return false;

        var displayRequest = ++_officialHeroDisplayRequest;
        _officialHeroTimer?.Stop();
        try
        {
            // 直接读取本地文件再交给图像解码器，避免非 ASCII 路径在 URL 转换中失效，
            // 也无需 WinRT 文件授权（未打包桌面应用没有 broadFileSystemAccess）。
            ImageSource bitmap;
            if (_officialHeroUseAntialias)
            {
                bitmap = await BackgroundImageLoader.LoadFileAsync(path);
                if (displayRequest != _officialHeroDisplayRequest) return false;
            }
            else
            {
                var bytes = await File.ReadAllBytesAsync(path);
                if (displayRequest != _officialHeroDisplayRequest) return false;
                var directBitmap = new BitmapImage();
                var maxEdge = BackgroundImageQualitySettings.GetMaxDecodeEdge(_officialHeroQuality);
                if (maxEdge > 0) directBitmap.DecodePixelWidth = maxEdge;
                using (var stream = new InMemoryRandomAccessStream())
                {
                    using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
                    {
                        writer.WriteBytes(bytes);
                        await writer.StoreAsync();
                        await writer.FlushAsync();
                        writer.DetachStream();
                    }
                    stream.Seek(0);
                    await directBitmap.SetSourceAsync(stream);
                }
                bitmap = directBitmap;
            }

            if (displayRequest != _officialHeroDisplayRequest) return false;

            _officialWallpaperIndex = -1;
            _officialHeroShowsCustom = true;
            ShowHeroBitmap(bitmap, "custom:" + Path.GetFullPath(path), animate, forceRefresh, path);
            ClearOfficialWallpaperSelection();
            UpdateOfficialHeroTimer();
            return true;
        }
        catch (Exception ex)
        {
            DebugLog.Info("MainPage.OfficialHero", $"Failed to load local wallpaper: {ex.Message}");
            if (displayRequest == _officialHeroDisplayRequest)
            {
                if (_officialHeroShowsCustom || _officialWallpaperIndex < 0)
                {
                    await ShowOfficialWallpaperAsync(0, animate: true, forceRefresh: true);
                }
                UpdateOfficialHeroTimer();
            }

            return false;
        }
    }

    /// <summary>只用一层 Image 显示当前背景；更换时在上层淡入，旧图留在下层。</summary>
    private void ShowHeroBitmap(ImageSource bitmap, string imageKey, bool animate,
        bool forceRefresh = false, string? sourceFilePath = null)
    {
        if (!forceRefresh && string.Equals(_officialHeroDisplayedUri, imageKey, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (!animate || string.IsNullOrEmpty(_officialHeroDisplayedUri))
        {
            _officialFadeStoryboard?.Stop();
            _officialFadeStoryboard = null;
            OfficialHeroImageA.Source = bitmap;
            OfficialHeroImageA.Opacity = 1;
            Canvas.SetZIndex(OfficialHeroImageA, 1);
            OfficialHeroImageB.Opacity = 0;
            Canvas.SetZIndex(OfficialHeroImageB, 0);
            _officialHeroTopLayer = 0;
            _officialHeroTopZ = 1;
        }
        else
        {
            var previous = _officialHeroTopLayer == 0 ? OfficialHeroImageA : OfficialHeroImageB;
            var target = _officialHeroTopLayer == 0 ? OfficialHeroImageB : OfficialHeroImageA;

            _officialFadeStoryboard?.Stop();
            previous.Opacity = 1;
            target.Source = bitmap;
            target.Opacity = 0;
            Canvas.SetZIndex(target, ++_officialHeroTopZ);

            var fade = new DoubleAnimation
            {
                From = 0,
                To = 1,
                Duration = new Duration(TimeSpan.FromMilliseconds(750)),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
            };
            Storyboard.SetTarget(fade, target);
            Storyboard.SetTargetProperty(fade, "Opacity");

            var storyboard = new Storyboard();
            storyboard.Children.Add(fade);
            _officialFadeStoryboard = storyboard;
            _officialHeroTopLayer = 1 - _officialHeroTopLayer;
            storyboard.Begin();
        }

        _officialHeroDisplayedUri = imageKey;
        WeakReferenceMessenger.Default.Send(new WallpaperDisplayChangedMessage(bitmap, sourceFilePath));
    }

    private async Task<bool> ShowOfficialWallpaperAsync(int index, bool animate, bool forceRefresh)
    {
        if (index < 0 || index >= OfficialWallpapers.Length) return false;

        var displayRequest = ++_officialHeroDisplayRequest;
        if (!forceRefresh && !_officialHeroShowsCustom && index == _officialWallpaperIndex) return true;
        _officialHeroTimer?.Stop();

        var wallpaper = OfficialWallpapers[index];
        ImageSource image;
        try
        {
            if (_officialHeroUseAntialias)
            {
                var filePath = Path.Combine(AppContext.BaseDirectory, "Assets", "Official", $"hero-{index + 1}.jpg");
                image = await BackgroundImageLoader.LoadFileAsync(filePath);
                if (displayRequest != _officialHeroDisplayRequest) return false;
            }
            else
            {
                var bitmap = new BitmapImage();
                var maxEdge = BackgroundImageQualitySettings.GetMaxDecodeEdge(_officialHeroQuality);
                if (maxEdge > 0) bitmap.DecodePixelWidth = maxEdge;
                bitmap.UriSource = new Uri(wallpaper.ImageUri);
                image = bitmap;
            }
        }
        catch (Exception ex)
        {
            DebugLog.Info("MainPage.OfficialHero", $"Failed to load processed official wallpaper: {ex.Message}");
            if (displayRequest != _officialHeroDisplayRequest) return false;
            // 图像增强管线出错时仍使用系统解码器，并继续遵守画质档位。
            var fallback = new BitmapImage();
            var maxEdge = BackgroundImageQualitySettings.GetMaxDecodeEdge(_officialHeroQuality);
            if (maxEdge > 0) fallback.DecodePixelWidth = maxEdge;
            fallback.UriSource = new Uri(wallpaper.ImageUri);
            image = fallback;
        }

        _officialHeroShowsCustom = false;
        ShowHeroBitmap(image, wallpaper.ImageUri, animate, forceRefresh,
            Path.Combine(AppContext.BaseDirectory, "Assets", "Official", $"hero-{index + 1}.jpg"));
        _officialWallpaperIndex = index;
        UpdateOfficialWallpaperSelection(index, wallpaper);
        return true;
    }

    private void ClearOfficialWallpaperSelection()
    {
        OfficialWallpaperCount.Text = "自定义";
        Button[] choices =
        {
            OfficialWallpaperChoice0,
            OfficialWallpaperChoice1,
            OfficialWallpaperChoice2,
            OfficialWallpaperChoice3
        };
        for (var i = 0; i < choices.Length; i++)
        {
            choices[i].BorderBrush = null;
        }
    }

    private void UpdateOfficialWallpaperSelection(int index, OfficialWallpaper wallpaper)
    {
        OfficialWallpaperCount.Text = $"{index + 1:00} / {OfficialWallpapers.Length:00}";

        Button[] choices =
        {
            OfficialWallpaperChoice0,
            OfficialWallpaperChoice1,
            OfficialWallpaperChoice2,
            OfficialWallpaperChoice3
        };
        var activeBrush = (Brush)Resources["OfficialDotActiveBrush"];

        for (var i = 0; i < choices.Length; i++)
        {
            choices[i].BorderBrush = i == index ? activeBrush : null;
        }
    }
}
