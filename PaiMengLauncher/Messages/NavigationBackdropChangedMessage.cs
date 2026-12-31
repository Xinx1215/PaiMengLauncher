/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

namespace PaiMengLauncher.Messages;

/// <summary>Controls whether the wallpaper/backdrop extends behind the navigation pane.</summary>
public sealed record NavigationBackdropChangedMessage(bool IsEnabled);
