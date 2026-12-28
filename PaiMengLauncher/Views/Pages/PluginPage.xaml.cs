/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using CommunityToolkit.Mvvm.Messaging;
using PaiMengLauncher.Messages;
using PaiMengLauncher.ViewModels;
using Microsoft.UI.Xaml.Controls;

namespace PaiMengLauncher.Views;

public sealed partial class PluginPage : Page
{
    public PluginViewModel ViewModel
    {
        get;
    }

    public MainViewModel MainViewModel
    {
        get;
    }

    public ControlPanelViewModel ControlPanelViewModel
    {
        get;
    }

    public PluginPage()
    {
        ViewModel = App.GetService<PluginViewModel>();
        MainViewModel = App.GetService<MainViewModel>();
        ControlPanelViewModel = App.GetService<ControlPanelViewModel>();

        InitializeComponent();

        ViewModel.DuplicateDetected += ViewModel_DuplicateDetected;

        WeakReferenceMessenger.Default.Register<ConstraintStateChangedMessage>(this, (_, _) =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!IsLoaded) return;
                ViewModel.LoadPlugins();
            });
        });
    }
}