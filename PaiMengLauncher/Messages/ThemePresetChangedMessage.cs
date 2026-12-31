/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using PaiMengLauncher.Models;

namespace PaiMengLauncher.Messages;

/// <summary>Sent when the user picks a theme preset in the settings page.</summary>
public sealed record ThemePresetChangedMessage(AppThemePreset Preset);
