/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Diagnostics;
using CommunityToolkit.Mvvm.Messaging;
using PaiMengLauncher.Contracts.Services;
using PaiMengLauncher.Helpers;
using PaiMengLauncher.Services;
using PaiMengLauncher.Services.UID;
using PaiMengLauncher.Views;
using Windows.Media.Core;
using Windows.Media.Playback;
using PaiMengLauncher.Activation;

namespace PaiMengLauncher;

public partial class App
{
    #region Background Tasks

    private const int BanCheckExitCode = 4;

    private const uint MB_YESNO = 0x00000004;
    private const int IDYES = 6;
    private static readonly TimeSpan AutomaticUpdateCheckInterval = TimeSpan.FromMinutes(30);
    private int _automaticUpdateCheckStarted;
    private WeakReference<UpdateNotificationWindow>? _activeUpdateWindow;


    private async Task<IReadOnlyList<string>> LoadUidLookupAsync()
    {
        try
        {
            var uidService = GetService<IUidLookupService>();
            return await uidService.LoadAndWriteUidsAsync();
        }
        catch (Exception ex)
        {
            DebugLog.Info("App.BackgroundTasks", $"[UidLookup] Write failed: {ex.Message}");
            return Array.Empty<string>();
        }
    }


    private async Task<bool> EnforceBanListAsync(IReadOnlyList<string>? knownUids = null)
    {
        BanCheckResult result;
        try
        {
            result = await GetService<Services.UID.BanCheckService>().CheckAsync(knownUids);
        }
        catch (Exception ex)
        {
            DebugLog.Info("App.BackgroundTasks", $"[BanCheck] Check failed, allowing through - {ex.Message}");
            return false;
        }

        if (!result.ShouldTerminate) return false;

        DebugLog.Info("App.BackgroundTasks",
            $"[BanCheck] !!! TERMINATING - {result.Outcome} (UID: {result.Uid ?? "n/a"})");

        var message = string.Format(
            "BanCheck_KilledMessage".GetLocalized(),
            Environment.NewLine,
            result.Uid ?? "-",
            result.Reason,
            result.AppealUrl);


        var choice = MessageBox(
            IntPtr.Zero,
            message,
            "BanCheck_KilledTitle".GetLocalized(),
            MB_YESNO | MB_ICONERROR);

        if (choice == IDYES)
        {
            OpenAppealUrl(result.AppealUrl);
        }

        await RequestShutdownAsync();
        return true;
    }


    private async Task RequestShutdownAsync()
    {
        try
        {
            var window = MainWindow;
            if (window != null)
            {
                await _mainDispatcherQueue.EnqueueAsync(() =>
                {
                    try
                    {
                        window.Close();
                    }
                    catch (Exception ex)
                    {
                        DebugLog.Info("App.BackgroundTasks", $"[BanCheck] Failed to close main window - {ex.Message}");
                    }
                });
            }
        }
        catch (Exception ex)
        {
            DebugLog.Info("App.BackgroundTasks", $"[BanCheck] Failed to schedule close - {ex.Message}");
        }


        await Task.Delay(150);

        Environment.Exit(BanCheckExitCode);
    }


    private static void OpenAppealUrl(string? url)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(url)) return;

            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            {
                DebugLog.Info("App.BackgroundTasks", $"[BanCheck] Refused to open non-http(s) appeal link: {url}");
                return;
            }

            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            DebugLog.Info("App.BackgroundTasks", $"[BanCheck] Failed to open appeal link - {ex.Message}");
        }
    }

    private async Task PlayStartupSoundDelayedAsync()
    {
        try
        {
            await Task.Delay(800);
            await PlayStartupSoundAsync();
        }
        catch (Exception ex)
        {
            DebugLog.Info("App.BackgroundTasks", $"Failed to play startup sound: {ex.Message}");
        }
    }

    private async Task CheckForAnnouncementAsync()
    {
        try
        {
            await Task.Delay(1500);

            var announcementService = GetService<IAnnouncementService>();
            var announcementUrl = await announcementService.CheckForNewAnnouncementAsync();

            if (!string.IsNullOrEmpty(announcementUrl))
            {
                await _mainDispatcherQueue.EnqueueAsync(() =>
                {
                    var announcementWindow = new WebAnnouncementWindow(announcementUrl);
                    announcementWindow.Activate();
                });
            }
        }
        catch (Exception ex)
        {
            DebugLog.Info("App.BackgroundTasks", $"[Announcement] Announcement check failed: {ex.Message}");
        }
    }

    private void EnsureAutomaticUpdateCheckStarted()
    {
        if (Interlocked.Exchange(ref _automaticUpdateCheckStarted, 1) != 0)
            return;

        _ = Task.Run(RunAutomaticUpdateCheckLoopAsync);
    }

    private async Task RunAutomaticUpdateCheckLoopAsync()
    {
        try
        {
            // Let the main window finish its first render before the startup request.
            await Task.Delay(500).ConfigureAwait(false);
            DebugLog.Info("App.BackgroundTasks",
                "[Update] GitHub update monitor started (immediate check, then every 30 minutes).");
            var runner = new PeriodicUpdateCheckRunner(
                _ => CheckAndShowUpdateWindowAsync(),
                AutomaticUpdateCheckInterval);
            await runner.RunAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            DebugLog.Info("App.BackgroundTasks", $"[Update] Background update monitor stopped: {ex.Message}");
        }
    }

    private async Task CheckStoragePathsAsync()
    {
        try
        {
            if (!AppPaths.HasMissingPaths)
            {
                return;
            }

            var lines = new List<string>();

            if (AppPaths.MissingDataDir != null)
            {
                lines.Add(string.Format(
                    "StoragePath_MissingDir".GetLocalized(),
                    "AgreementPage_UserDataDir".GetLocalized(),
                    AppPaths.MissingDataDir));
            }

            if (AppPaths.MissingCacheDir != null)
            {
                lines.Add(string.Format(
                    "StoragePath_MissingDir".GetLocalized(),
                    "AgreementPage_CacheDir".GetLocalized(),
                    AppPaths.MissingCacheDir));
            }

            lines.Add(string.Format(
                "StoragePath_MissingHint".GetLocalized(),
                "NavSettings".GetLocalized(),
                "SectionStoragePaths".GetLocalized()));

            var notification = new Messages.NotificationMessage(
                "StoragePath_MissingTitle".GetLocalized(),
                string.Join(Environment.NewLine, lines),
                Messages.NotificationType.Warning,
                0);

            DebugLog.Info("App.BackgroundTasks", $"[AppPaths] Missing storage path: {string.Join(" | ", lines)}");

            await Task.Delay(1200);

            await _mainDispatcherQueue.EnqueueAsync(() =>
            {
                WeakReferenceMessenger.Default.Send(notification);
            });
        }
        catch (Exception ex)
        {
            DebugLog.Info("App.BackgroundTasks", $"[AppPaths] Startup storage path check failed: {ex.Message}");
        }
    }

    internal async Task PlayStartupSoundAsync()
    {
        try
        {
            var localSettingsService = GetService<ILocalSettingsService>();

            var soundEnabled = await localSettingsService.ReadSettingAsync("IsStartupSoundEnabled");
            bool isSoundEnabled = soundEnabled != null && Convert.ToBoolean(soundEnabled);

            if (!isSoundEnabled) return;

            var soundPath = await localSettingsService.ReadSettingAsync("StartupSoundPath");
            if (soundPath == null || string.IsNullOrEmpty(soundPath.ToString())) return;

            string path = soundPath.ToString();
            if (!File.Exists(path))
            {
                DebugLog.Info("App.BackgroundTasks", $"Startup sound file not found: {path}");
                return;
            }

            await _mainDispatcherQueue.EnqueueAsync(() =>
            {
                try
                {
                    var mediaPlayer = new MediaPlayer();
                    MediaPlayerHelper.DisableSystemMediaControls(mediaPlayer);
                    mediaPlayer.Source = MediaSource.CreateFromUri(new Uri(path));
                    mediaPlayer.Volume = 0.7;

                    int disposed = 0;

                    void DisposeOnce()
                    {
                        if (Interlocked.Exchange(ref disposed, 1) == 0)
                        {
                            try
                            {
                                mediaPlayer.Dispose();
                            }
                            catch
                            {
                            }
                        }
                    }

                    mediaPlayer.MediaEnded += (s, e) => DisposeOnce();
                    mediaPlayer.MediaFailed += (s, e) => DisposeOnce();
                    mediaPlayer.Play();

                    var timer = _mainDispatcherQueue.CreateTimer();
                    timer.Interval = TimeSpan.FromSeconds(30);
                    timer.Tick += (s, e) =>
                    {
                        timer.Stop();
                        DisposeOnce();
                    };
                    timer.Start();
                }
                catch (Exception ex)
                {
                    DebugLog.Info("App.BackgroundTasks", $"Startup sound playback exception: {ex.Message}");
                }
            });
        }
        catch (Exception ex)
        {
            DebugLog.Info("App.BackgroundTasks", $"Startup sound processing failed: {ex.Message}");
        }
    }

    internal void ShowUpdateOfferIfAvailable(UpdateCheckResult result)
    {
        if (!result.ShouldShowUpdate || result.AvailableUpdate is not { } offer || MainWindow == null)
            return;

        if (_activeUpdateWindow != null &&
            _activeUpdateWindow.TryGetTarget(out var existingWindow) && existingWindow != null)
        {
            existingWindow.Activate();
            return;
        }

        DebugLog.Info("App.BackgroundTasks",
            $"Preparing GitHub update window, version: {offer.Version}, asset: {offer.InstallerName}");
        MainWindow.Activate();

        var updateWindow = new UpdateNotificationWindow(
            result.UpdateInfoUrl,
            result.IsPreview,
            showUpdateButton: true,
            updateOffer: offer);
        updateWindow.Title = string.Format("App_UpdateNoticeTitle_Format".GetLocalized(), offer.Version);
        updateWindow.Closed += (_, _) =>
        {
            if (_activeUpdateWindow != null &&
                _activeUpdateWindow.TryGetTarget(out var current) &&
                ReferenceEquals(current, updateWindow))
                _activeUpdateWindow = null;
        };
        _activeUpdateWindow = new WeakReference<UpdateNotificationWindow>(updateWindow);
        updateWindow.Activate();
    }

    private async Task CheckAndShowUpdateWindowAsync()
    {
        try
        {
            var updateService = GetService<IUpdateService>();
            var result = await updateService.CheckUpdateAsync().ConfigureAwait(false);
            var devBuildService = GetService<IDevBuildDetectionService>();
            var isDevBuild = devBuildService.IsDevBuild;

            await _mainDispatcherQueue.EnqueueAsync(() =>
            {
                WeakReferenceMessenger.Default.Send(new Messages.DevBuildDetectionCompletedMessage(isDevBuild));
                if (isDevBuild && MainWindow is MainWindow mainWindow)
                {
                    mainWindow.ShowDevBuildBadge();
                    WeakReferenceMessenger.Default.Send(new Messages.BackgroundRefreshMessage());
                }

                ShowUpdateOfferIfAvailable(result);
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            DebugLog.Info("App.BackgroundTasks", $"GitHub update check failed quietly: {ex.Message}");
        }
    }

    #endregion
}
