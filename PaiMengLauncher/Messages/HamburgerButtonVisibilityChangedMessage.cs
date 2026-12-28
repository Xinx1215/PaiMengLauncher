/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using CommunityToolkit.Mvvm.Messaging.Messages;

namespace PaiMengLauncher.Messages
{
    public class HamburgerButtonVisibilityChangedMessage : ValueChangedMessage<bool>
    {
        public HamburgerButtonVisibilityChangedMessage(bool isEnabled) : base(isEnabled)
        {
        }
    }
}