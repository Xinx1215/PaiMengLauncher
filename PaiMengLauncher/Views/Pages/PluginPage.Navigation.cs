/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using PaiMengLauncher.Models;
using PaiMengLauncher.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace PaiMengLauncher.Views;

public sealed partial class PluginPage
{
    #region 插件配置导航

    private bool _isConfigNavigating;

    private async void OnConfigClick(object sender, RoutedEventArgs e)
    {
        if (_isConfigNavigating || sender is not Button { Tag: PluginItem item } || !item.HasConfig)
        {
            return;
        }

        var frame = Frame;
        if (frame == null || !ReferenceEquals(frame.Content, this))
        {
            return;
        }

        _isConfigNavigating = true;
        try
        {
            var folderName = new DirectoryInfo(item.DirectoryPath).Name;
            // Every library plugin opens the shared configuration workspace. Built-in targets
            // are selected by the view model; third-party ones are added from their own folder.
            var navView = FindParentNavigationView(this);
            var pageType = typeof(PluginSettingsPage);

            ExitStoryboard.Begin();
            await Task.Delay(300);
            if (!ReferenceEquals(frame.Content, this))
            {
                return;
            }

            if (!frame.Navigate(pageType, item,
                    new Microsoft.UI.Xaml.Media.Animation.SuppressNavigationTransitionInfo()))
            {
                ExitStoryboard.Stop();
                EntranceStoryboard.Begin();
                return;
            }

            if (navView != null)
            {
                foreach (var menuItem in navView.MenuItems)
                {
                    if (menuItem is NavigationViewItem navItem &&
                        navItem.Tag?.ToString() == "PaiMengLauncher.ViewModels.PluginSettingsViewModel")
                    {
                        navView.SelectedItem = navItem;
                        break;
                    }
                }
            }
        }
        finally
        {
            _isConfigNavigating = false;
        }
    }

    private NavigationView FindParentNavigationView(DependencyObject child)
    {
        DependencyObject parentObject = VisualTreeHelper.GetParent(child);
        if (parentObject == null) return null;

        if (parentObject is NavigationView parent) return parent;

        return FindParentNavigationView(parentObject);
    }

    #endregion
}
