/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace PaiMengLauncher.Services.Background;

/// <summary>
/// Restyles the brushes already referenced by loaded pages. StaticResource
/// resolves a Brush instance once, so replacing dictionary entries would not
/// update controls that are already on screen; mutating the instances in place
/// updates every reference and lets us restore the original look exactly.
/// </summary>
internal static class LiquidGlassThemeEngine
{
    private static readonly Dictionary<Brush, BrushSnapshot> BrushSnapshots = new();
    private static readonly Dictionary<string, AppResourceSnapshot> AppSnapshots = new(StringComparer.Ordinal);
    private static bool _appOverridesApplied;

    private sealed class BrushSnapshot
    {
        public bool IsAcrylic;
        public Color Color;
        public double Opacity;
        public Color TintColor;
        public double TintOpacity;
        public Color FallbackColor;
    }

    private sealed record AppResourceSnapshot(object? Value, bool Existed);

    public static bool IsApplied => _appOverridesApplied || BrushSnapshots.Count > 0;

    public static void ApplyElement(FrameworkElement? element)
    {
        if (element?.Resources == null) return;
        if (element.GetType().Name.Contains("XamlControlsResources", StringComparison.Ordinal)) return;
        ApplyResources(element.Resources);
    }

    public static void ApplyResources(ResourceDictionary dictionary)
    {
        try
        {
            WalkDictionary(dictionary, new HashSet<ResourceDictionary>());
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Info("LiquidGlassTheme", $"ApplyResources failed: {ex.Message}");
        }
    }

    private static void WalkDictionary(ResourceDictionary dictionary, HashSet<ResourceDictionary> visited)
    {
        if (!visited.Add(dictionary)) return;

        // Theme dictionaries first (Light/Default/Dark).
        try
        {
            foreach (var value in dictionary.ThemeDictionaries.Values)
            {
                if (value is ResourceDictionary themeDictionary)
                    WalkDictionary(themeDictionary, visited);
            }
        }
        catch
        {
        }

        // The rest of the app's own dictionaries. Skip WinUI's bundled control
        // resources: they are large and none of their keys belong to this theme.
        try
        {
            foreach (var merged in dictionary.MergedDictionaries)
            {
                if (merged == null || merged.GetType().Name.Contains("XamlControlsResources", StringComparison.Ordinal))
                    continue;
                WalkDictionary(merged, visited);
            }
        }
        catch
        {
        }

        List<object> keys;
        try
        {
            keys = dictionary.Keys.ToList();
        }
        catch
        {
            return;
        }

        foreach (var rawKey in keys)
        {
            if (rawKey is not string key) continue;
            if (!IsThemeBrushKey(key)) continue;
            object? value;
            try
            {
                value = dictionary[rawKey];
            }
            catch
            {
                continue;
            }

            if (value is Brush brush)
                ApplyToBrush(brush, key);
        }
    }

    private static void ApplyToBrush(Brush brush, string key)
    {
        try
        {
            if (brush is SolidColorBrush solid)
            {
                if (!TryGetSolidColor(key, out var newColor)) return;
                if (!BrushSnapshots.ContainsKey(solid))
                {
                    BrushSnapshots[solid] = new BrushSnapshot
                    {
                        IsAcrylic = false,
                        Color = solid.Color,
                        Opacity = solid.Opacity
                    };
                }
                solid.Color = newColor;
                solid.Opacity = 1.0;
            }
            else if (brush is AcrylicBrush acrylic)
            {
                if (!TryGetAcrylicColor(key, out var tintColor, out var tintOpacity, out var fallbackColor))
                    return;
                if (!BrushSnapshots.ContainsKey(acrylic))
                {
                    BrushSnapshots[acrylic] = new BrushSnapshot
                    {
                        IsAcrylic = true,
                        TintColor = acrylic.TintColor,
                        TintOpacity = acrylic.TintOpacity,
                        FallbackColor = acrylic.FallbackColor,
                        Opacity = acrylic.Opacity
                    };
                }
                acrylic.TintColor = tintColor;
                acrylic.TintOpacity = tintOpacity;
                // FallbackColor keeps its alpha on purpose: when Windows visual
                // effects are disabled this paints translucent navy glass over
                // the blurred wallpaper instead of an opaque grey card.
                acrylic.FallbackColor = fallbackColor;
                acrylic.Opacity = 1.0;
            }
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Info("LiquidGlassTheme", $"Style brush '{key}' failed: {ex.Message}");
        }
    }

    public static void ApplyApplicationOverrides()
    {
        if (_appOverridesApplied) return;
        var resources = Application.Current?.Resources;
        if (resources == null) return;

        foreach (var (key, brush) in BuildApplicationBrushes())
        {
            try
            {
                object? original = null;
                var existed = false;
                try
                {
                    // Only a locally stored value may be put back by Restore.
                    // Application.Resources[key] also resolves theme/default
                    // dictionaries. Storing that resolved brush as a local
                    // override would pin the dark-theme colour and stop it from
                    // following a later switch back to Light/System.
                    existed = resources.Keys.Any(existing => Equals(existing, key));
                    if (existed)
                        original = resources[key];
                }
                catch
                {
                    existed = false;
                    original = null;
                }

                AppSnapshots[key] = new AppResourceSnapshot(original, existed);
                resources[key] = brush;
            }
            catch (Exception ex)
            {
                Helpers.DebugLog.Info("LiquidGlassTheme", $"Application override '{key}' failed: {ex.Message}");
            }
        }
        _appOverridesApplied = true;
    }

    public static void Restore()
    {
        foreach (var (brush, snapshot) in BrushSnapshots.ToList())
        {
            try
            {
                if (snapshot.IsAcrylic && brush is AcrylicBrush acrylic)
                {
                    acrylic.TintColor = snapshot.TintColor;
                    acrylic.TintOpacity = snapshot.TintOpacity;
                    acrylic.FallbackColor = snapshot.FallbackColor;
                    acrylic.Opacity = snapshot.Opacity;
                }
                else if (!snapshot.IsAcrylic && brush is SolidColorBrush solid)
                {
                    solid.Color = snapshot.Color;
                    solid.Opacity = snapshot.Opacity;
                }
            }
            catch
            {
            }
        }
        BrushSnapshots.Clear();

        var resources = Application.Current?.Resources;
        if (resources != null)
        {
            foreach (var (key, snapshot) in AppSnapshots.ToList())
            {
                try
                {
                    if (snapshot.Existed && snapshot.Value != null)
                        resources[key] = snapshot.Value;
                    else
                        resources.Remove(key);
                }
                catch
                {
                }
            }
        }
        AppSnapshots.Clear();
        _appOverridesApplied = false;
    }

    private static bool IsThemeBrushKey(string key)
    {
        return key is "SafeCardBrush" or "SafeBorderBrush" or "SafeHoverBrush" or "SafeTrackBrush" or
                   "SafeTextBrush" or "SafeSecondaryTextBrush" or "SafeGlassBrush" or
                   "PanelCardBrush" or "PanelCardHoverBrush" or "PanelGlassBrush" or
                   "PanelTextBrush" or "PanelSecondaryTextBrush" or
                   "CardButtonBackgroundBrush" or "CardButtonHoverBrush" or
                   "CustomPanelBackgroundBrush" or "IosGlassBrush" or
                   "BatchActionAcrylicBrush" or "GachaHeaderGlassBrush" or
                   "LaunchButtonBackgroundBrush" or "LaunchButtonHoverBrush" or
                   "ImageSourceCardBrush" or "ImageSourceRailBrush" or
                   "OfficialBgPanelBrush" or "OfficialBgStrokeBrush" or "OfficialBgTileBrush" or
                   "SkeletonFillBrush" or "NewsSkeletonBarBrush" or
                   "BannerOverlayButtonBackgroundBrush" or "ImageSourceOverlayButtonBrush";
    }

    private static bool TryGetSolidColor(string key, out Color color)
    {
        switch (key)
        {
            case "SafeCardBrush":
            case "PanelCardBrush":
            case "CardButtonBackgroundBrush":
                color = Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF);
                return true;
            case "SafeHoverBrush":
            case "PanelCardHoverBrush":
            case "CardButtonHoverBrush":
                color = Color.FromArgb(0x3D, 0xFF, 0xFF, 0xFF);
                return true;
            case "SafeTrackBrush":
            case "SkeletonFillBrush":
            case "NewsSkeletonBarBrush":
            case "OfficialBgTileBrush":
            case "ImageSourceRailBrush":
                color = Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF);
                return true;
            case "SafeBorderBrush":
            case "OfficialBgStrokeBrush":
                color = Color.FromArgb(0x4D, 0x9C, 0xC7, 0xFF);
                return true;
            case "SafeTextBrush":
            case "PanelTextBrush":
                color = Color.FromArgb(0xFF, 0xF4, 0xF8, 0xFF);
                return true;
            case "SafeSecondaryTextBrush":
            case "PanelSecondaryTextBrush":
                color = Color.FromArgb(0xC7, 0xC9, 0xDC, 0xF5);
                return true;
            case "CustomPanelBackgroundBrush":
                color = Color.FromArgb(0xA6, 0x0E, 0x1B, 0x30);
                return true;
            case "BannerOverlayButtonBackgroundBrush":
            case "ImageSourceOverlayButtonBrush":
                color = Color.FromArgb(0x99, 0x0E, 0x1B, 0x30);
                return true;
            case "LaunchButtonHoverBrush":
                color = Color.FromArgb(0x45, 0xFF, 0xFF, 0xFF);
                return true;
            default:
                color = default;
                return false;
        }
    }

    private static bool TryGetAcrylicColor(string key, out Color tintColor, out double tintOpacity,
        out Color fallbackColor)
    {
        switch (key)
        {
            case "IosGlassBrush":
                tintColor = Color.FromArgb(0xFF, 0x15, 0x2A, 0x47);
                tintOpacity = 0.26;
                fallbackColor = Color.FromArgb(0x8C, 0x13, 0x25, 0x3F);
                return true;
            case "LaunchButtonBackgroundBrush":
                tintColor = Color.FromArgb(0xFF, 0x25, 0x63, 0xEB);
                tintOpacity = 0.72;
                fallbackColor = Color.FromArgb(0xCC, 0x25, 0x63, 0xEB);
                return true;
            case "BatchActionAcrylicBrush":
                tintColor = Color.FromArgb(0xFF, 0x14, 0x26, 0x3F);
                tintOpacity = 0.35;
                fallbackColor = Color.FromArgb(0xD9, 0x14, 0x26, 0x3F);
                return true;
            case "GachaHeaderGlassBrush":
            case "ImageSourceCardBrush":
                tintColor = Color.FromArgb(0xFF, 0x0F, 0x1D, 0x33);
                tintOpacity = 0.28;
                fallbackColor = Color.FromArgb(0xA6, 0x0F, 0x1D, 0x33);
                return true;
            case "SafeGlassBrush":
            case "PanelGlassBrush":
                tintColor = Color.FromArgb(0xFF, 0x10, 0x21, 0x3A);
                tintOpacity = 0.24;
                fallbackColor = Color.FromArgb(0x8C, 0x10, 0x21, 0x3A);
                return true;
            case "OfficialBgPanelBrush":
                tintColor = Color.FromArgb(0xFF, 0x0F, 0x1D, 0x33);
                tintOpacity = 0.30;
                fallbackColor = Color.FromArgb(0xBD, 0x0F, 0x1D, 0x33);
                return true;
            default:
                tintColor = default;
                tintOpacity = 0;
                fallbackColor = default;
                return false;
        }
    }

    private static Dictionary<string, Brush> BuildApplicationBrushes()
    {
        static SolidColorBrush Solid(uint argb) => new(Color.FromArgb(
            (byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));

        var border = Solid(0x4D9CC7FF);
        var card = Solid(0x33FFFFFF);
        var primary = Solid(0xFFF4F8FF);
        var secondary = Solid(0xC7C9DCF5);
        return new Dictionary<string, Brush>(StringComparer.Ordinal)
        {
            ["CardStrokeColorDefaultBrush"] = border,
            ["CardStrokeColorSecondaryBrush"] = Solid(0x339CC7FF),
            ["CardBackgroundFillColorDefaultBrush"] = card,
            ["CardBackgroundFillColorSecondaryBrush"] = Solid(0x26FFFFFF),
            ["ControlFillColorDefaultBrush"] = Solid(0x26FFFFFF),
            ["ControlFillColorSecondaryBrush"] = Solid(0x3DFFFFFF),
            ["ControlFillColorTertiaryBrush"] = Solid(0x4DFFFFFF),
            ["ControlFillColorDisabledBrush"] = Solid(0x14FFFFFF),
            ["ControlStrokeColorDefaultBrush"] = border,
            ["ControlStrokeColorSecondaryBrush"] = Solid(0x339CC7FF),
            ["DividerStrokeColorDefaultBrush"] = Solid(0x26FFFFFF),
            ["SubtleFillColorSecondaryBrush"] = Solid(0x1FFFFFFF),
            ["SubtleFillColorTertiaryBrush"] = Solid(0x29FFFFFF),
            ["TextFillColorPrimaryBrush"] = primary,
            ["TextFillColorSecondaryBrush"] = secondary,
            ["TextFillColorTertiaryBrush"] = Solid(0x99B9CFE8),
            ["TextFillColorDisabledBrush"] = Solid(0x66B9CFE8),
            ["SolidBackgroundFillColorBaseBrush"] = Solid(0xF20A1526),
            ["SolidBackgroundFillColorSecondaryBrush"] = Solid(0xF2101C30),
            ["SolidBackgroundFillColorTertiaryBrush"] = Solid(0xF214243B),
            ["AcrylicBackgroundFillColorDefaultBrush"] = Solid(0xD9122036),
            ["LayerFillColorDefaultBrush"] = Solid(0x26102038),
            ["NavigationViewContentBackground"] = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0)),
            ["NavigationViewItemBackground"] = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0)),
            ["NavigationViewItemBackgroundPointerOver"] = Solid(0x1FFFFFFF),
            ["NavigationViewItemBackgroundPressed"] = Solid(0x26FFFFFF),
            ["NavigationViewItemBackgroundSelected"] = Solid(0x332F80FF),
            ["NavigationViewItemBackgroundSelectedPointerOver"] = Solid(0x4D3B82F6),
            ["NavigationViewItemBackgroundSelectedPressed"] = Solid(0x663B82F6),
            ["NavigationViewItemForeground"] = primary,
            ["NavigationViewItemForegroundPointerOver"] = primary,
            ["NavigationViewItemForegroundSelected"] = primary,
            ["NavigationViewSelectionIndicatorForeground"] = Solid(0xFF60A5FA)
        };
    }
}
