/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.ComponentModel;
using System.Diagnostics;
using PaiMengLauncher.Contracts.Services;
using PaiMengLauncher.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using PaiMengLauncher.Helpers;

namespace PaiMengLauncher.Views;

public sealed partial class MainPage : Page
{
    private bool _isInitialized;
    private bool _isInitializing;
    private bool _isViewModelAttached;

    public MainViewModel ViewModel
    {
        get;
    }

    public XamlUICommand OpenLinkCommand
    {
        get;
    }

    public MainPage()
    {
        ViewModel = App.GetService<MainViewModel>();
        DataContext = ViewModel;
        InitializeComponent();
        InitializeOfficialHero();

        Unloaded += (_, _) => DetachViewModel();

        Loaded += (_, _) =>
        {
            LaunchButtonOverlayBorder.Opacity = ViewModel.IsGameRunning ? 0.0 : 1.0;
        };

        OpenLinkCommand = new XamlUICommand();
        OpenLinkCommand.ExecuteRequested += (sender, args) =>
        {
            if (args.Parameter is string url)
            {
                OpenLink(url);
            }
        };
    }

    #region 页面生命周期

    private void AttachViewModel()
    {
        if (_isViewModelAttached) return;
        _isViewModelAttached = true;
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        ViewModel.InfoCardToggledRequested += OnInfoCardToggledRequested;
        ViewModel.SetHomeViewLoaded(true);
    }

    private void DetachViewModel()
    {
        if (!_isViewModelAttached) return;
        _isViewModelAttached = false;
        ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
        ViewModel.InfoCardToggledRequested -= OnInfoCardToggledRequested;
        ViewModel.SetHomeViewLoaded(false);
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (_isInitialized)
        {
            _ = ViewModel.OnPageReturnedAsync();
        }
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        AttachViewModel();
        EntranceStoryboard.Begin();

        InitializeBannerDisplay();

        SyncDailyNoteState();

        SyncCheckinState();

        InitializeNewsSkeleton();

        if (!_isInitialized && !_isInitializing)
        {
            _isInitializing = true;
            try
            {
                var localSettings = App.GetService<ILocalSettingsService>();
                var accepted = await localSettings.ReadSettingAsync("UserAgreementAccepted");
                if (accepted == null || !Convert.ToBoolean(accepted)) return;
                await ViewModel.InitializeAsync();
                _isInitialized = true;
            }
            catch (Exception ex)
            {
                // Page_Loaded is async void. Keep transient settings/network
                // failures retryable on the next visit instead of letting them
                // escape to the global unhandled-exception handler.
                DebugLog.Info("MainPage", $"Home initialization deferred: {ex.Message}");
            }
            finally
            {
                _isInitializing = false;
            }
        }
    }

    private void ViewModel_PropertyChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsGameRunning))
        {
            AnimateLaunchButtonOverlay(ViewModel.IsGameRunning ? 0.0 : 1.0);
        }
        else if (e.PropertyName == nameof(MainViewModel.CurrentBanner))
        {
            _ = DispatcherQueue.TryEnqueue(() => TransitionToBanner(ViewModel.CurrentBanner));
        }
        else if (e.PropertyName == nameof(MainViewModel.IsDailyNoteLoaded))
        {
            if (DispatcherQueue.HasThreadAccess)
                UpdateDailyNoteVisualState();
            else
                _ = DispatcherQueue.TryEnqueue(UpdateDailyNoteVisualState);
        }
        else if (e.PropertyName == nameof(MainViewModel.IsCheckinLoaded))
        {
            _ = DispatcherQueue.TryEnqueue(() => AnimateCheckinTransition(ViewModel.IsCheckinLoaded));
        }
        else if (e.PropertyName == nameof(MainViewModel.IsNewsLoaded))
        {
            _ = DispatcherQueue.TryEnqueue(OnNewsContentLoaded);
        }
    }

    #endregion

    #region 共享辅助

    private async void OpenLink(string url)
    {
        if (!string.IsNullOrEmpty(url))
        {
            try
            {
                var uri = new Uri(url);
                await Windows.System.Launcher.LaunchUriAsync(uri);
                DebugLog.Info("MainPage", $"Opening link: {url}");
            }
            catch (Exception ex)
            {
                DebugLog.Info("MainPage", $"Failed to open link: {ex.Message}");
            }
        }
    }

    private static DoubleAnimation CreateDoubleAnimation(DependencyObject target, string property, double to,
        Duration duration, EasingFunctionBase easing)
    {
        var animation = new DoubleAnimation
        {
            To = to,
            Duration = duration,
            EasingFunction = easing,
            EnableDependentAnimation = true
        };

        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        return animation;
    }

    #endregion
}
