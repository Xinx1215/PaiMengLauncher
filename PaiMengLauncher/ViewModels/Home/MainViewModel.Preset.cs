/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PaiMengLauncher.Activation;
using PaiMengLauncher.Helpers;
using PaiMengLauncher.Messages;
using PaiMengLauncher.Views;
using Microsoft.UI.Xaml;

namespace PaiMengLauncher.ViewModels;

public partial class MainViewModel
{
    #region 置顶预设

    [ObservableProperty] private Visibility _presetCardVisibility = Visibility.Collapsed;
    [ObservableProperty] private ObservableCollection<PresetModel> _pinnedPresets = new();
    public bool IsPinnedPresetsEmpty => PinnedPresets.Count == 0;

    public IAsyncRelayCommand OpenPresetManagerCommand
    {
        get;
    }

    public IRelayCommand<PresetModel> QuickSwitchPresetCommand
    {
        get;
    }

    private async Task OpenPresetManagerAsync()
    {
        var window = new PresetManagerWindow();
        window.Closed += async (s, e) =>
        {
            await LoadPinnedPresetsAsync();
        };
        window.Activate();
    }

    private void RefreshPresetsActiveStatus(string activeId)
    {
        foreach (var preset in PinnedPresets)
        {
            preset.IsActive = (preset.Id == activeId);
        }
    }

    private string GetActivePresetIdFromFile() =>
        PluginPresetStorage.ReadActivePresetId(AppPaths.PluginPresetsDir);

    public async Task LoadPinnedPresetsAsync()
    {
        var pinnedIdsJson = await _localSettingsService.ReadSettingAsync("PinnedPresetIds");
        List<string> pinnedIds = new();
        if (pinnedIdsJson != null)
        {
            try
            {
                pinnedIds = JsonSerializer.Deserialize<List<string>>(pinnedIdsJson.ToString());
            }
            catch
            {
            }
        }

        var presets = await Task.Run(() => PluginPresetStorage.ReadPresets(AppPaths.PluginPresetsDir));
        var activeId = GetActivePresetIdFromFile();
        var pinned = new HashSet<string>(pinnedIds, StringComparer.OrdinalIgnoreCase);
        await _dispatcherQueue.EnqueueAsync(() =>
        {
            PinnedPresets.Clear();
            foreach (var preset in presets)
            {
                if (!pinned.Contains(preset.Id)) continue;

                preset.IsActive = preset.Id == activeId;
                PinnedPresets.Add(preset);
            }

            OnPropertyChanged(nameof(IsPinnedPresetsEmpty));
        });
    }

    private void QuickSwitchPreset(PresetModel targetPreset)
    {
        if (targetPreset == null) return;
        try
        {
            // The full settings page loads preferences asynchronously. Quick switching only
            // needs the preset list and INI write, so avoid the synchronous preference reads
            // in the default constructor on the UI thread.
            var pluginVM = new PluginSettingsViewModel(deferConfigurationLoading: true);
            if (!pluginVM.BeginQuickPresetSwitch())
            {
                _notificationService.Show("Main_PresetSwitchFailed".GetLocalized(),
                    "Main_PresetNotFound".GetLocalized(), NotificationType.Error, 3000);
                return;
            }

            var fullPreset = pluginVM.AvailablePresets.FirstOrDefault(p => p.Id == targetPreset.Id);

            if (fullPreset != null)
            {
                pluginVM.SwitchPreset(fullPreset);
                RefreshPresetsActiveStatus(targetPreset.Id);
            }
            else
            {
                _notificationService.Show("Main_PresetSwitchFailed".GetLocalized(),
                    "Main_PresetNotFound".GetLocalized(), NotificationType.Error, 3000);
            }
        }
        catch (Exception ex)
        {
            _notificationService.Show("Main_PresetSwitchFailed".GetLocalized(), ex.Message, NotificationType.Error,
                3000);
        }
    }

    #endregion
}
