/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using PaiMengLauncher.Helpers;
using PaiMengLauncher.Models;
using PaiMengLauncher.Services.Background;
using Windows.Foundation;
using Windows.UI;

namespace PaiMengLauncher;

public sealed partial class MainWindow
{
    private bool? _navigationPaneTransparentState;
    private RectangleGeometry? _navPaneBackdropClip;
    private Rect _navPaneBackdropClipRect;
    private SolidColorBrush? _navPaneBackdropTintBrush;
    private Color _navPaneBackdropTintColor;

    private async Task LoadLiquidGlassThemeSettingAsync()
    {
        try
        {
            var raw = await _localSettingsService.ReadSettingAsync("AppThemePreset");
            _isLiquidGlassTheme = raw != null &&
                Enum.TryParse(raw.ToString(), out AppThemePreset preset) &&
                preset == AppThemePreset.LiquidGlass;
        }
        catch
        {
            _isLiquidGlassTheme = false;
        }
    }

    private async Task LoadNavPaneBackdropSettingAsync()
    {
        try
        {
            var raw = await _localSettingsService.ReadSettingAsync(
                PaiMengLauncher.ViewModels.SettingsViewModel.NavigationBackdropSettingKey);
            _isNavPaneBackdropEnabled = raw is bool flag
                ? flag
                : raw != null && bool.TryParse(raw.ToString(), out var parsed) && parsed;
        }
        catch
        {
            _isNavPaneBackdropEnabled = false;
        }
        UpdateNavigationPaneBackdrop();
    }

    private void ApplyLiquidGlassEngine()
    {
        // The homepage always keeps its own theme and clear wallpaper. Liquid Glass
        // styles only the other content pages, and is restored when returning home.
        if (!_isLiquidGlassTheme || _isMainPageDisplayed) return;
        LiquidGlassThemeEngine.ApplyResources(Application.Current.Resources);
        LiquidGlassThemeEngine.ApplyApplicationOverrides();
        if (Content is FrameworkElement root)
            LiquidGlassThemeEngine.ApplyElement(root);
    }

    /// <summary>Applies or restores the Liquid Glass page palette at runtime.</summary>
    private void ApplyLiquidGlassThemePreset(bool enabled)
    {
        if (_isExit) return;
        _isLiquidGlassTheme = enabled;
        try
        {
            SyncPageTheme();
        }
        catch (Exception ex)
        {
            DebugLog.Info("MainWindow.LiquidGlass", $"Theme apply failed: {ex.Message}");
        }

        UpdateBackgroundOverlayTheme();
        RefreshPageOverlayForCurrentContent();
    }

    private void OnNavigationBackdropSettingChanged(bool enabled)
    {
        _isNavPaneBackdropEnabled = enabled;
        UpdateNavigationPaneBackdrop();
    }

    /// <summary>
    /// Makes the navigation pane transparent when the backdrop should pass behind it,
    /// and restores the pane's own brushes when the option is off.
    /// </summary>
    private void ApplyNavigationPaneBrushState()
    {
        if (NavigationView == null) return;
        var transparent = _isNavPaneBackdropEnabled && NavigationView.Visibility == Visibility.Visible;
        if (_navigationPaneTransparentState == transparent) return;
        try
        {
            foreach (var themeEntry in NavigationView.Resources.ThemeDictionaries)
            {
                if (themeEntry.Value is not ResourceDictionary dictionary) continue;
                foreach (var key in new[] { "NavigationViewDefaultPaneBackground", "NavigationViewExpandedPaneBackground" })
                {
                    if (!dictionary.ContainsKey(key)) continue;
                    if (dictionary[key] is not AcrylicBrush brush) continue;

                    if (transparent)
                    {
                        brush.Opacity = 0;
                        continue;
                    }

                    brush.Opacity = 1;
                    if (string.Equals(themeEntry.Key?.ToString(), "Light", StringComparison.OrdinalIgnoreCase))
                    {
                        brush.TintColor = Color.FromArgb(255, 255, 255, 255);
                        brush.TintOpacity = 0.6;
                        brush.FallbackColor = Color.FromArgb(229, 255, 255, 255);
                    }
                    else
                    {
                        brush.TintColor = Color.FromArgb(255, 0, 0, 0);
                        brush.TintOpacity = 0.15;
                        brush.FallbackColor = Color.FromArgb(204, 0, 0, 0);
                    }
                }
            }
            _navigationPaneTransparentState = transparent;
        }
        catch (Exception ex)
        {
            DebugLog.Info("MainWindow.NavBackdrop", $"Failed to update pane brush: {ex.Message}");
        }
    }

    /// <summary>
    /// Keeps the page background and the navigation strip visually continuous. When the
    /// root overlay is already visible it supplies both areas directly; otherwise only
    /// the area behind the navigation pane is drawn here. The same wallpaper/blur source
    /// and crop are used so toggling the option never changes the background's position.
    /// </summary>
    private void UpdateNavigationPaneBackdrop()
    {
        try
        {
            if (_isExit || NavigationView == null || RootGrid == null ||
                NavPaneBackdropHost == null || NavPaneBackdropImage == null || NavPaneBackdropTint == null)
                return;

            ApplyNavigationPaneBrushState();

            if (!_isNavPaneBackdropEnabled || NavigationView.Visibility != Visibility.Visible)
            {
                NavPaneBackdropHost.Visibility = Visibility.Collapsed;
                return;
            }

            var rootProvidesBackdrop = _isOverlayShown && !_isOnboardingBackdrop &&
                !_isMainPageDisplayed && (_isWallpaperOnOtherPagesEnabled || _isAcrylicOverlayEnabled);
            if (rootProvidesBackdrop || _isVideoBackground)
            {
                NavPaneBackdropHost.Visibility = Visibility.Collapsed;
                return;
            }

            var rootWidth = RootGrid.ActualWidth;
            var rootHeight = RootGrid.ActualHeight;
            var paneWidth = NavigationView.IsPaneOpen
                ? NavigationView.OpenPaneLength
                : NavigationView.CompactPaneLength;
            if (rootWidth <= 0 || rootHeight <= 0 || paneWidth <= 0)
            {
                NavPaneBackdropHost.Visibility = Visibility.Collapsed;
                return;
            }

            NavPaneBackdropHost.Width = paneWidth;
            NavPaneBackdropHost.Height = rootHeight;
            var clipRect = new Rect(0, 0, paneWidth, rootHeight);
            if (_navPaneBackdropClip == null)
            {
                _navPaneBackdropClip = new RectangleGeometry();
                NavPaneBackdropHost.Clip = _navPaneBackdropClip;
            }
            if (_navPaneBackdropClipRect.X != clipRect.X || _navPaneBackdropClipRect.Y != clipRect.Y ||
                _navPaneBackdropClipRect.Width != clipRect.Width ||
                _navPaneBackdropClipRect.Height != clipRect.Height)
            {
                _navPaneBackdropClip.Rect = clipRect;
                _navPaneBackdropClipRect = clipRect;
            }
            NavPaneBackdropImage.Width = rootWidth;
            NavPaneBackdropImage.Height = rootHeight;
            NavPaneBackdropImage.HorizontalAlignment = HorizontalAlignment.Left;
            NavPaneBackdropImage.VerticalAlignment = VerticalAlignment.Top;

            var actualTheme = RootGrid.ActualTheme;
            if (actualTheme == ElementTheme.Default)
                actualTheme = Application.Current.RequestedTheme == ApplicationTheme.Dark
                    ? ElementTheme.Dark
                    : ElementTheme.Light;
            var isDark = actualTheme == ElementTheme.Dark;

            ImageSource? image = null;
            var imageOpacity = 1.0;
            var tint = isDark ? Color.FromArgb(255, 32, 32, 32) : Color.FromArgb(255, 255, 255, 255);

            if (_displayedWallpaperSource != null)
            {
                if (WantsAcrylicBackdrop)
                    EnsureAcrylicBackdropStarted();

                if (CanShowAcrylicBackdrop)
                {
                    image = _acrylicBlurSource;
                    imageOpacity = _backgroundImageOpacity;
                    tint = isDark
                        ? Color.FromArgb(153, 32, 32, 32)
                        : Color.FromArgb(153, 255, 255, 255);
                }
                else
                {
                    image = _displayedWallpaperSource;
                    imageOpacity = _backgroundImageOpacity;
                    tint = isDark
                        ? Color.FromArgb(88, 8, 12, 24)
                        : Color.FromArgb(20, 255, 255, 255);
                }
            }

            if (image != null)
            {
                NavPaneBackdropImage.Source = image;
                NavPaneBackdropImage.Opacity = imageOpacity;
                NavPaneBackdropImage.Visibility = Visibility.Visible;
            }
            else
            {
                NavPaneBackdropImage.Source = null;
                NavPaneBackdropImage.Visibility = Visibility.Collapsed;
            }

            if (_navPaneBackdropTintBrush == null)
            {
                _navPaneBackdropTintBrush = new SolidColorBrush(tint);
                _navPaneBackdropTintColor = tint;
                NavPaneBackdropTint.Fill = _navPaneBackdropTintBrush;
            }
            else if (_navPaneBackdropTintColor.A != tint.A || _navPaneBackdropTintColor.R != tint.R ||
                     _navPaneBackdropTintColor.G != tint.G || _navPaneBackdropTintColor.B != tint.B)
            {
                _navPaneBackdropTintColor = tint;
                _navPaneBackdropTintBrush.Color = tint;
            }
            NavPaneBackdropTint.Visibility = Visibility.Visible;
            NavPaneBackdropHost.Visibility = Visibility.Visible;
        }
        catch (ObjectDisposedException)
        {
        }
        catch (System.Runtime.InteropServices.COMException)
        {
        }
    }
}
