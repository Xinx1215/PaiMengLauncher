/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using CommunityToolkit.Mvvm.ComponentModel;

namespace PaiMengLauncher.ViewModels;

/// <summary>
/// A configuration target shown in the plugin settings selector. Built-in targets use the
/// active main/lightweight installation; library targets point at their own plugin folder.
/// </summary>
public sealed class PluginConfigurationTarget : ObservableObject
{
    private string _displayName;

    public PluginConfigurationTarget(string displayName, string folderName, string directoryPath,
        string configPath, string dllPath)
    {
        _displayName = displayName;
        FolderName = folderName;
        DirectoryPath = directoryPath;
        ConfigPath = configPath;
        DllPath = dllPath;
    }

    public string DisplayName
    {
        get => _displayName;
        set => SetProperty(ref _displayName, value);
    }

    public string FolderName { get; }

    public string DirectoryPath { get; }

    public string ConfigPath { get; }

    public string DllPath { get; }
}
