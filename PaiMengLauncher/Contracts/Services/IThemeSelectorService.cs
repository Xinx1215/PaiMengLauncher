/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using Microsoft.UI.Xaml;
using PaiMengLauncher.Models;

namespace PaiMengLauncher.Contracts.Services;

public interface IThemeSelectorService
{
    ElementTheme Theme
    {
        get;
    }

    AppThemePreset Preset { get; }

    Task InitializeAsync();

    Task SetThemeAsync(ElementTheme theme);

    Task SetThemePresetAsync(AppThemePreset preset);

    Task SetRequestedThemeAsync();
}
