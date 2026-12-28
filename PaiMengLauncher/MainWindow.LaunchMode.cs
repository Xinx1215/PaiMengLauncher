/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Runtime.InteropServices;
using PaiMengLauncher.Helpers;
using PaiMengLauncher.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace PaiMengLauncher;

public sealed partial class MainWindow
{
    // 与插件页开关、主页启动按钮和持久化层使用同一个 MainViewModel，不另建一份模式状态。
    public MainViewModel MainVM => App.GetService<MainViewModel>();

    private async void OnQuickPluginLaunchClick(object sender, RoutedEventArgs e)
    {
        await SetQuickLaunchModeAsync(true);
    }

    private async void OnQuickNormalLaunchClick(object sender, RoutedEventArgs e)
    {
        await SetQuickLaunchModeAsync(false);
    }

    private async Task SetQuickLaunchModeAsync(bool enabled)
    {
        var viewModel = MainVM;
        if (viewModel.UseInjection == enabled)
        {
            SyncQuickLaunchModeChecks();
            return;
        }

        if (enabled && RuntimeInformation.OSArchitecture is Architecture.Arm or Architecture.Arm64)
        {
            var dialog = new ContentDialog
            {
                Title = "Plugin_ArchWarning_Title".GetLocalized(),
                Content = "Plugin_ArchWarning_Content".GetLocalized(),
                PrimaryButtonText = "Plugin_ArchWarning_Continue".GetLocalized(),
                CloseButtonText = "CancelBtn".GetLocalized(),
                XamlRoot = (Content as FrameworkElement)?.XamlRoot
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            {
                SyncQuickLaunchModeChecks();
                return;
            }
        }

        viewModel.UseInjection = enabled;
        // 菜单项选中态由共享状态重算；保存和回读由 MainViewModel 的串行队列负责。
        SyncQuickLaunchModeChecks();
    }

    private void SyncQuickLaunchModeChecks()
    {
        var enabled = MainVM.UseInjection;
        QuickPluginLaunchItem.IsChecked = enabled;
        QuickNormalLaunchItem.IsChecked = !enabled;
    }
}
