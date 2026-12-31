/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using CommunityToolkit.Mvvm.Messaging.Messages;

namespace PaiMengLauncher.Messages;

/// <summary>Raised when the Liquid Glass appearance preset is entered or left.</summary>
public sealed class LiquidGlassThemeChangedMessage : ValueChangedMessage<bool>
{
    public LiquidGlassThemeChangedMessage(bool isEnabled) : base(isEnabled)
    {
    }
}
