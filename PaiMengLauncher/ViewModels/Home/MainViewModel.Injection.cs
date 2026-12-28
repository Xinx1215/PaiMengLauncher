/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PaiMengLauncher.Helpers;
using PaiMengLauncher.Models;

namespace PaiMengLauncher.ViewModels;

public partial class MainViewModel
{
    #region 注入模块

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LaunchModeDisplayText))]
    [NotifyPropertyChangedFor(nameof(IsNormalLaunch))]
    private bool _useInjection;

    // 标题栏快捷入口显示当前启动方式，与插件页开关共用同一份状态。
    public string LaunchModeDisplayText =>
        UseInjection ? "LaunchMode_Plugin".GetLocalized() : "LaunchMode_Normal".GetLocalized();

    public bool IsNormalLaunch => !UseInjection;

    [ObservableProperty] private string _injectionModule = "DLL";
    [ObservableProperty] private ObservableCollection<InjectionModuleInfo> _availableInjectionModules = new();

    public IRelayCommand<InjectionModuleInfo> SelectInjectionModuleCommand
    {
        get;
    }

    private long _injectionSaveGeneration;

    partial void OnUseInjectionChanged(bool value)
    {
        var generation = Interlocked.Increment(ref _injectionSaveGeneration);
        // Start in property-change order rather than handing independent work items to the
        // thread pool. The service gate makes a following launch wait for this write.
        _ = PersistInjectionSettingAsync(value, generation);
    }

    private async Task PersistInjectionSettingAsync(bool value, long generation)
    {
        try
        {
            await _gameLauncherService.SetUseInjectionAsync(value);
            var actual = await _gameLauncherService.GetUseInjectionAsync();
            // Only the newest request may repair the UI. A stale readback must not flip the
            // switch back while a later toggle is still saving.
            if (generation == Volatile.Read(ref _injectionSaveGeneration) && actual != value)
            {
                await UpdateUI(() => UseInjection = actual);
            }
        }
        catch (Exception ex)
        {
            DebugLog.Info("MainViewModel", $"[Injection] Failed to persist option: {ex.Message}");
        }
        finally
        {
            await UpdateUI(() => UpdateLaunchButtonState());
        }
    }

    private void InitializeInjectionModules()
    {
        AvailableInjectionModules = new ObservableCollection<InjectionModuleInfo>
        {
            new()
            {
                Id = "DLL", Name = "InjectionBuiltIn".GetLocalized(),
                Description = "InjectionBuiltInDesc".GetLocalized(), IsSelected = true
            }
        };
    }

    private void SelectInjectionModule(InjectionModuleInfo module)
    {
        if (module == null) return;

        InjectionModule = module.Id;

        foreach (var m in AvailableInjectionModules)
        {
            m.IsSelected = m.Id == module.Id;
        }

        _ = _localSettingsService.SaveSettingAsync("InjectionModule", module.Id);
    }

    private async Task LoadInjectionModuleAsync()
    {
        try
        {
            var saved = await _localSettingsService.ReadSettingAsync("InjectionModule");
            // The old standalone EXE loader is no longer shipped. Migrate stale selections to
            // the managed suspended-process bridge so injection still works after an upgrade.
            var moduleId = "DLL";
            InjectionModule = moduleId;

            foreach (var m in AvailableInjectionModules)
            {
                m.IsSelected = m.Id == moduleId;
            }
        }
        catch
        {
        }
    }

    #endregion
}
