/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Diagnostics;
using CommunityToolkit.Mvvm.Messaging;
using PaiMengLauncher.Contracts.Services;
using PaiMengLauncher.Helpers;
using PaiMengLauncher.Messages;
using PaiMengLauncher.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace PaiMengLauncher.Views;

public sealed partial class SettingsPage : Page
{
    #region 字段

    private Window _easterEggWindow;

    private bool _cpuUsageWarningToggleLoaded;

    private bool _isNavigatingFromMenu;
    private DispatcherTimer? _navLockTimer;

    private static readonly string[] _sectionTags =
    {
        SettingsSectionIds.Appearance, SettingsSectionIds.HomeCards, SettingsSectionIds.GameAnnouncement,
        SettingsSectionIds.Widgets, SettingsSectionIds.Notes, SettingsSectionIds.HomeText,
        SettingsSectionIds.ImageSource, SettingsSectionIds.Background, SettingsSectionIds.WindowEffects,
        SettingsSectionIds.LaunchConfig, SettingsSectionIds.Screenshots, SettingsSectionIds.QuickFps,
        SettingsSectionIds.Checkin,
        SettingsSectionIds.Language, SettingsSectionIds.WindowBehavior, SettingsSectionIds.Startup,
        SettingsSectionIds.StartupSound, SettingsSectionIds.AdvancedOptions, SettingsSectionIds.StoragePaths,
        SettingsSectionIds.SecurityAuth,
        SettingsSectionIds.Mcp
    };

    private readonly List<SettingsSearchResult> _searchIndex = new();
    private FrameworkElement? _highlightedRow;
    private Microsoft.UI.Xaml.Media.Brush? _highlightedRowOriginalBackground;
    private DispatcherTimer? _highlightTimer;

    private bool _isRecordingHotkey;
    private bool _isCheckingForUpdates;

    #endregion

    #region 初始化与页面生命周期

    public SettingsViewModel ViewModel
    {
        get;
    }

    public string AppVersionText => string.Format("AppVersionFormat".GetLocalized(), AppVersionHelper.FullVersion);

    private async void OnCheckUpdateClick(object sender, RoutedEventArgs e)
    {
        if (_isCheckingForUpdates) return;

        _isCheckingForUpdates = true;
        CheckUpdateButton.IsEnabled = false;
        ShowUpdateCheckStatus("UpdateService_Checking".GetLocalized());
        try
        {
            var result = await App.GetService<IUpdateService>().CheckUpdateAsync();
            var succeeded = !string.IsNullOrWhiteSpace(result.ServerVersion);
            var message = (result.ShouldShowUpdate
                ? "UpdateService_NewVersionFound"
                : succeeded ? "UpdateService_UpToDate" : "UpdateService_Unreachable").GetLocalized();

            ShowUpdateCheckStatus(message);
            if (result.ShouldShowUpdate && result.AvailableUpdate != null)
            {
                if (Application.Current is App app)
                    app.ShowUpdateOfferIfAvailable(result);
                return;
            }

            WeakReferenceMessenger.Default.Send(new NotificationMessage(
                "SectionUpdate".GetLocalized(),
                message,
                succeeded ? NotificationType.Information : NotificationType.Warning,
                5000));
        }
        catch (Exception ex)
        {
            DebugLog.Info("SettingsPage", $"Manual update check failed: {ex.Message}");
            var message = string.Format("UpdateService_CheckFailed_Format".GetLocalized(), ex.Message);
            ShowUpdateCheckStatus(message);
            WeakReferenceMessenger.Default.Send(new NotificationMessage(
                "SectionUpdate".GetLocalized(),
                message,
                NotificationType.Warning,
                5000));
        }
        finally
        {
            _isCheckingForUpdates = false;
            CheckUpdateButton.IsEnabled = true;
        }
    }

    private void ShowUpdateCheckStatus(string message)
    {
        UpdateCheckStatusText.Text = message;
        UpdateCheckStatusText.Visibility = Visibility.Visible;
    }

    private async void OnAboutProjectClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!await Windows.System.Launcher.LaunchUriAsync(new Uri("https://github.com/Xinx1215/PaiMengLauncher")))
            {
                DebugLog.Info("SettingsPage", "Opening the project page was not completed by the system.");
            }
        }
        catch (Exception ex)
        {
            DebugLog.Info("SettingsPage", $"Failed to open the project page: {ex.Message}");
        }
    }

    public SettingsPage()
    {
        ViewModel = App.GetService<SettingsViewModel>();
        DataContext = ViewModel;
        InitializeComponent();

        ViewModel.SectionLoadCompleted += OnSettingsSectionLoadCompletedAsync;
        RegisterQuickFpsSettingsListener();
    }

    protected async override void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        DebugLog.Info("SettingsPage", "SettingsPage.OnNavigatedTo.Start");

        if (ViewModel != null)
        {
            await ViewModel.ReloadSettingsAsync();
        }

        DebugLog.Info("SettingsPage", "SettingsPage.OnNavigatedTo.End");
    }

    private void Page_Loaded(object sender, RoutedEventArgs e)
    {
        DebugLog.Info("SettingsPage", "SettingsPage.PageLoaded");
        EntranceStoryboard.Begin();
        UpdateTemporaryDeveloperAuthUi();
        RefreshQuickFpsSettingsUi();

        _isNavigatingFromMenu = true;
        if (SettingsNavigationView.SelectedItem == null)
        {
            SettingsNavigationView.SelectedItem =
                SettingsNavigationView.MenuItems.OfType<NavigationViewItem>().FirstOrDefault();
        }

        _isNavigatingFromMenu = false;
    }

    private async Task OnSettingsSectionLoadCompletedAsync(string sectionId)
    {
        try
        {
            switch (sectionId)
            {
                case SettingsSectionIds.AdvancedOptions:
                    await UpdateDeviceInfoRowVisibilityAsync();
                    break;

                case SettingsSectionIds.QuickFps:
                    RefreshQuickFpsSettingsUi();
                    break;

                case SettingsSectionIds.Updates:
                    await UpdatePredownloadDevVisibilityAsync();
                    break;

                case SettingsSectionIds.SecurityAuth:
                    await RefreshModTrustUiAsync();
                    UpdateTemporaryDeveloperAuthUi();
                    break;
            }
        }
        catch (Exception ex)
        {
            DebugLog.Info("SettingsPage", $"[SettingsPage] Failed to refresh section {sectionId}: {ex.Message}");
        }
    }

    #endregion

    #region 对话框辅助

    private async Task<ContentDialogResult> ShowSafeDialogAsync(ContentDialog dialog)
    {
        try
        {
            return await dialog.ShowAsync();
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            await Task.Delay(300);
            try
            {
                return await dialog.ShowAsync();
            }
            catch
            {
                return ContentDialogResult.None;
            }
        }
    }

    #endregion
}
