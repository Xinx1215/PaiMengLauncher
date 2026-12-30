/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Diagnostics;
using CommunityToolkit.Mvvm.Messaging;
using PaiMengLauncher.Contracts.Services;
using PaiMengLauncher.Helpers;
using PaiMengLauncher.Services;
using PaiMengLauncher.Services.Background;
using PaiMengLauncher.ViewModels;
using Microsoft.UI.Xaml;

namespace PaiMengLauncher;

public partial class App
{
    #region Startup

    protected async override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            base.OnLaunched(args);
            DebugLog.Info("App.Startup", "App startup begin");

            _mainDispatcherQueue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();


            GetService<ILocalSettingsService>().StartBackgroundLoad();
            await GetService<PrivacySettingsService>().LoadAsync();

            await GetService<LightweightPluginService>().InitializeAsync();
            await GetService<QuickFpsHotkeyService>().InitializeAsync();

            await VerifyResourceFilesAsync();

            await ApplyLanguageSettingAsync();
            // 重制版不连接派蒙作者侧遥测、约束/封禁、公告、翻译或更新服务。

            if (!AppPaths.IsFirstRun)
            {
                await SetDefaultThemeAsync();
            }
            else
            {
                WeakReferenceMessenger.Default.Register<Messages.AgreementAcceptedMessage>(this, (r, m) =>
                {
                    WeakReferenceMessenger.Default.Unregister<Messages.AgreementAcceptedMessage>(r);
                    _mainDispatcherQueue.TryEnqueue(async () =>
                    {
                        await SetDefaultThemeAsync();
                        _ = Task.Run(RegisterOrUpdateDeviceFingerprintAsync);
                        (MainWindow as MainWindow)?.StartMiyousheShopPlans();
                        EnsureAutomaticUpdateCheckStarted();
                    });
                });
            }

            var accountManager = GetService<AccountManager>();
            await accountManager.InitializeAsync();
            try
            {
                var gameLauncher = GetService<IGameLauncherService>();
                if (!gameLauncher.IsGamePathSelected())
                {
                    var detectedGamePath = await GamePathFinder.FindGamePathAsync();
                    if (!string.IsNullOrWhiteSpace(detectedGamePath))
                    {
                        await gameLauncher.SaveGamePathAsync(detectedGamePath);
                        DebugLog.Info("App.Startup", $"Game installation located automatically: {detectedGamePath}");
                    }
                }
            }
            catch (Exception detectEx)
            {
                DebugLog.Info("App.Startup", $"Automatic game path detection skipped: {detectEx.Message}");
            }
            MainWindow = new MainWindow();
            _cpuUsageMonitor = new ProcessCpuUsageMonitor(_mainDispatcherQueue, GetService<ILocalSettingsService>());
            _cpuUsageMonitor.Start();
            if (MainWindow is MainWindow mainWindow)
            {
                await mainWindow.InitializeWindowSizeAsync();
            }

            var activationService = GetService<IActivationService>();
            await activationService.ActivateAsync(args);

            DebugLog.Info("App.Startup", "App main window activated");

            try
            {
                var mcpHost = GetService<PaiMengLauncher.Services.Mcp.McpHostService>();
                _ = mcpHost.StartIfEnabledAsync();
            }
            catch (Exception ex)
            {
                DebugLog.Info("App.Startup", $"[App] MCP service start skipped: {ex.Message}");
            }

            var shouldRunBackgroundTasks = !AppPaths.IsFirstRun &&
                                           !(MainWindow is MainWindow mw && mw.IsAgreementShowing);
            if (shouldRunBackgroundTasks)
            {
                _ = Task.Run(RegisterOrUpdateDeviceFingerprintAsync);

                (MainWindow as MainWindow)?.StartMiyousheShopPlans();

                EnsureAutomaticUpdateCheckStarted();

                _ = Task.Run(PlayStartupSoundDelayedAsync);

                _ = Task.Run(CheckStoragePathsAsync);

                _ = Task.Run(ReportAccountStorageWarningAsync);

                _ = Task.Run(SyncStartupRegistrationAsync);

                ProcessStartupLaunchArguments();
            }

            DebugLog.Info("App.Startup", "App startup complete");
        }
        catch (Exception ex)
        {
            DebugLog.Info("App.Startup", $"Startup failed: {ex.Message}");
            LogException(ex, "OnLaunched (启动流程异常)");
            ShowCrashDialog("Crash_Source_AppStartup".GetLocalized(), ex);
            Environment.Exit(-1);
        }
    }

    private static async Task RegisterOrUpdateDeviceFingerprintAsync()
    {
        try
        {
            var result = await GetService<Services.MiHoYo.Fingerprint.DeviceFpService>()
                .WaitStartupSyncAsync();

            if (result.Outcome is not Services.MiHoYo.Fingerprint.DeviceFpService.FingerprintSyncOutcome.Failed)
            {
                return;
            }

            DebugLog.Info("App.Startup",
                $"[DeviceFp] Startup sync failed (hadFingerprint={result.HadFingerprint}): {result.Error}");
            // 指纹同步只影响可选社区能力；启动失败仅记录日志，不弹出红色错误通知。
        }
        catch (Exception ex)
        {
            DebugLog.Info("App.Startup", $"[DeviceFp] Startup registration/update failed: {ex.Message}");
        }
    }

    private async Task ReportAccountStorageWarningAsync()
    {
        try
        {
            var warning = GetService<AccountManager>().StorageWarning;
            if (warning == null)
                return;

            DebugLog.Warn("App.Startup",
                $"[AccountManager] Account storage unavailable: {warning.Path} ({warning.Reason})");

            var notification = new Messages.NotificationMessage(
                "AccountStorage_UnavailableTitle".GetLocalized(),
                string.Format("AccountStorage_UnavailableMessage".GetLocalized(), warning.Path),
                Messages.NotificationType.Warning,
                0);

            await Task.Delay(1200);

            _mainDispatcherQueue.TryEnqueue(() => WeakReferenceMessenger.Default.Send(notification));
        }
        catch (Exception ex)
        {
            DebugLog.Info("App.Startup", $"[AccountManager] Startup account storage report failed: {ex.Message}");
        }
    }

    private async Task SetDefaultThemeAsync()
    {
        try
        {
            var localSettings = GetService<ILocalSettingsService>();
            var isThemeInitialized = await localSettings.ReadSettingAsync("IsThemeInitialized");

            if (isThemeInitialized == null)
            {
                DebugLog.Info("App.Startup", "Initializing default theme to Light (Snowfeather White).");
                var themeService = GetService<IThemeSelectorService>();

                await themeService.SetThemeAsync(ElementTheme.Light);

                await localSettings.SaveSettingAsync("IsThemeInitialized", true);
            }
        }
        catch (Exception ex)
        {
            DebugLog.Info("App.Startup", $"Failed to set default theme: {ex.Message}");
        }
    }

    private static async Task SyncStartupRegistrationAsync()
    {
        try
        {
            var settingsService = GetService<ILocalSettingsService>();
            var startupJson = await settingsService.ReadSettingAsync(LocalSettingsService.IsStartupEnabledKey);
            var requestedEnabled = startupJson != null && Convert.ToBoolean(startupJson);

            if (requestedEnabled || StartupManager.IsRegistered())
            {
                StartupManager.ResolveEnabledState(requestedEnabled);
            }
        }
        catch (Exception ex)
        {
            DebugLog.Info("App.Startup", $"[App] Failed to sync startup registry entry: {ex.Message}");
        }
    }

    private async Task VerifyResourceFilesAsync()
    {
        try
        {
            var resourceManager = new Microsoft.Windows.ApplicationModel.Resources.ResourceManager();

            var resourceMap = resourceManager.MainResourceMap;

            var resourceCandidate = resourceMap.GetValue("Resources/AppDisplayName");

            if (resourceCandidate != null)
            {
                var test = resourceCandidate.ValueAsString;
                DebugLog.Info("App.Startup", $"Resource load succeeded: {test}");
            }
            else
            {
                DebugLog.Info("App.Startup", "Warning: resource AppDisplayName not found");
            }
        }
        catch (Exception ex)
        {
            DebugLog.Info("App.Startup", $"Resource load failed critically: {ex.Message}");
        }
    }

    private async Task ApplyLanguageSettingAsync()
    {
        try
        {
            var localSettingsService = GetService<ILocalSettingsService>();
            var languageValue = await localSettingsService.ReadSettingAsync("AppLanguage");

            DebugLog.Info("App.Startup",
                $"[App] ApplyLanguageSettingAsync: raw value='{languageValue}' (type={languageValue?.GetType().Name ?? "null"})");

            var language = languageValue != null && int.TryParse(languageValue.ToString(), out var languageCode)
                ? (AppLanguage)languageCode
                : AppLanguage.Default;
            var culture = LanguagePreferenceResolver.Resolve(
                language,
                Windows.System.UserProfile.GlobalizationPreferences.Languages);

            DebugLog.Info("App.Startup", $"[App] ApplyLanguageSettingAsync: language={language}, culture='{culture}'");
            ResourceExtensions.SetLanguage(culture);
        }
        catch (Exception ex)
        {
            DebugLog.Info("App.Startup", $"[App] ApplyLanguageSettingAsync ERROR: {ex.Message}");
        }
    }

    private void ApplyLanguageSetting()
    {
        try
        {
            var localSettingsService = GetService<ILocalSettingsService>();
            var languageValue = localSettingsService.ReadSettingAsync("AppLanguage").Result;

            if (languageValue != null)
            {
                if (!int.TryParse(languageValue.ToString(), out var languageCode))
                    return;

                var culture = LanguagePreferenceResolver.Resolve(
                    (AppLanguage)languageCode,
                    Windows.System.UserProfile.GlobalizationPreferences.Languages);
                Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = culture;
            }
        }
        catch (Exception ex)
        {
            DebugLog.Info("App.Startup", $"Failed to apply language setting: {ex.Message}");
        }
    }

    #endregion
}
