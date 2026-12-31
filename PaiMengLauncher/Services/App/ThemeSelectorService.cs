/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using PaiMengLauncher.Contracts.Services;
using PaiMengLauncher.Helpers;
using PaiMengLauncher.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;

namespace PaiMengLauncher.Services
{
    public class ThemeSelectorService : IThemeSelectorService
    {
        private const string SettingsKey = "AppBackgroundRequestedTheme";
        private const string PresetSettingsKey = "AppThemePreset";

        public ElementTheme Theme
        {
            get;
            set;
        } = ElementTheme.Light;

        public AppThemePreset Preset { get; private set; } = AppThemePreset.Light;

        private readonly ILocalSettingsService _localSettingsService;
        private readonly SemaphoreSlim _themeGate = new(1, 1);

        public ThemeSelectorService(ILocalSettingsService localSettingsService)
        {
            _localSettingsService = localSettingsService;
        }

        public async Task InitializeAsync()
        {
            var storedPreset = await _localSettingsService.ReadSettingAsync(PresetSettingsKey);
            if (storedPreset != null && Enum.TryParse(storedPreset.ToString(), out AppThemePreset preset))
            {
                Preset = preset;
                Theme = PresetToElementTheme(Preset);
            }
            else
            {
                Theme = await LoadThemeFromSettingsAsync();
                Preset = Theme switch
                {
                    ElementTheme.Dark => AppThemePreset.Dark,
                    ElementTheme.Default => AppThemePreset.System,
                    _ => AppThemePreset.Light
                };
            }

            try
            {
                var appThemeColorObj = await _localSettingsService.ReadSettingAsync("AppThemeColor");
                if (appThemeColorObj != null)
                {
                    string appThemeColor = appThemeColorObj.ToString();
                    if (!string.IsNullOrEmpty(appThemeColor))
                    {
                        ThemeHelper.ApplyThemeColor(appThemeColor);
                    }
                }
            }
            catch
            {
            }
        }

        public async Task SetThemeAsync(ElementTheme theme)
        {
            await _themeGate.WaitAsync();
            try
            {
                Theme = theme;
                Preset = theme switch
                {
                    ElementTheme.Dark => AppThemePreset.Dark,
                    ElementTheme.Default => AppThemePreset.System,
                    _ => AppThemePreset.Light
                };

                await SavePresetInSettingsAsync(Preset);
                await ApplyRequestedThemeCoreAsync();
                await SaveThemeInSettingsAsync(Theme);
            }
            finally
            {
                _themeGate.Release();
            }
        }

        public async Task SetThemePresetAsync(AppThemePreset preset)
        {
            await _themeGate.WaitAsync();
            try
            {
                Preset = preset;
                Theme = PresetToElementTheme(preset);

                await SavePresetInSettingsAsync(preset);
                await SaveThemeInSettingsAsync(Theme);
                await ApplyRequestedThemeCoreAsync();
            }
            finally
            {
                _themeGate.Release();
            }
        }

        public async Task SetRequestedThemeAsync()
        {
            await _themeGate.WaitAsync();
            try
            {
                await ApplyRequestedThemeCoreAsync();
            }
            finally
            {
                _themeGate.Release();
            }
        }

        private Task ApplyRequestedThemeCoreAsync()
        {
            if (App.MainWindow?.Content is FrameworkElement rootElement)
            {
                // Switching the theme is cheap. The old implementation captured the whole
                // window into a RenderTargetBitmap on every switch, causing large UI-thread
                // stalls and memory spikes. Apply the theme in place instead.
                rootElement.RequestedTheme = Theme;
                TitleBarHelper.UpdateTitleBar(Theme);
            }

            return Task.CompletedTask;
        }

        private async Task<ElementTheme> LoadThemeFromSettingsAsync()
        {
            var themeName = await _localSettingsService.ReadSettingAsync(SettingsKey);
            if (themeName != null && Enum.TryParse(themeName.ToString(), out ElementTheme cachedTheme))
            {
                return cachedTheme;
            }
            return ElementTheme.Light;
        }

        private async Task SaveThemeInSettingsAsync(ElementTheme theme)
        {
            await _localSettingsService.SaveSettingAsync(SettingsKey, theme.ToString());
        }

        private async Task SavePresetInSettingsAsync(AppThemePreset preset)
        {
            await _localSettingsService.SaveSettingAsync(PresetSettingsKey, preset.ToString());
        }

        private static ElementTheme PresetToElementTheme(AppThemePreset preset)
        {
            return preset switch
            {
                AppThemePreset.Light => ElementTheme.Light,
                AppThemePreset.Dark => ElementTheme.Dark,
                AppThemePreset.System => ElementTheme.Default,
                AppThemePreset.LiquidGlass => ElementTheme.Dark,
                _ => ElementTheme.Default
            };
        }
    }
}
