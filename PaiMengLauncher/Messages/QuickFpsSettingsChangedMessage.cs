/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using CommunityToolkit.Mvvm.Messaging.Messages;
using PaiMengLauncher.Models;

namespace PaiMengLauncher.Messages;

public class QuickFpsSettingsChangedMessage : ValueChangedMessage<QuickFpsSettings>
{
    public QuickFpsSettingsChangedMessage(QuickFpsSettings settings) : base(settings)
    {
    }
}