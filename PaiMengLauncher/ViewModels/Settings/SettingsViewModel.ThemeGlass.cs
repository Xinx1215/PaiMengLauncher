/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using PaiMengLauncher.Models;
using PaiMengLauncher.Messages;

namespace PaiMengLauncher.ViewModels;

public partial class SettingsViewModel
{
    public const string NavigationBackdropSettingKey = "IsNavPaneBackdropEnabled";

    [ObservableProperty]
    private AppThemePreset _selectedThemePreset = AppThemePreset.Light;

    [ObservableProperty]
    private bool _isNavPaneBackdropEnabled;

    // RadioButton evaluates Command.CanExecute before x:Bind has always finished
    // assigning CommandParameter (it may supply its default integer group index).
    // Accept object and ignore non-preset values instead of throwing during load.
    public IRelayCommand<object> SwitchThemePresetCommand { get; }

    internal static bool TryParseThemePresetParameter(object? parameter, out AppThemePreset preset)
    {
        if (parameter is AppThemePreset typed)
        {
            preset = typed;
            return true;
        }
        if (parameter is string text && Enum.TryParse(text, true, out preset))
            return true;
        preset = default;
        return false;
    }

    private async Task SwitchThemePresetAsync(AppThemePreset preset)
    {
        if (SelectedThemePreset == preset && _themeSelectorService.Preset == preset)
            return;

        SelectedThemePreset = preset;
        var leavingLiquidGlass = _themeSelectorService.Preset == AppThemePreset.LiquidGlass &&
            preset != AppThemePreset.LiquidGlass;
        try
        {
            // Restore the original brushes before changing the root theme. Some
            // controls hold the brush instance they resolved while Liquid Glass
            // was active; restoring afterwards would leave those references dark.
            if (leavingLiquidGlass)
                WeakReferenceMessenger.Default.Send(new ThemePresetChangedMessage(preset));

            await _themeSelectorService.SetThemePresetAsync(preset);
            if (preset == AppThemePreset.LiquidGlass)
                WeakReferenceMessenger.Default.Send(new ThemePresetChangedMessage(preset));
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Info("Settings.Theme", $"Failed to change theme preset: {ex.Message}");
        }
    }

    partial void OnIsNavPaneBackdropEnabledChanged(bool value)
    {
        if (_isInitializing) return;
        _ = SaveNavigationBackdropAsync(value);
    }

    private async Task SaveNavigationBackdropAsync(bool value)
    {
        try
        {
            await _localSettingsService.SaveSettingAsync(NavigationBackdropSettingKey, value);
            WeakReferenceMessenger.Default.Send(new NavigationBackdropChangedMessage(value));
        }
        catch (Exception ex)
        {
            Helpers.DebugLog.Info("Settings.Background", $"Failed to save navigation backdrop setting: {ex.Message}");
        }
    }
}
