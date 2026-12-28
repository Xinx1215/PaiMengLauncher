/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using CommunityToolkit.Mvvm.Messaging.Messages;

namespace PaiMengLauncher.Messages;

public sealed class GameContentRefreshMessage : ValueChangedMessage<bool>
{
    public GameContentRefreshMessage() : base(true)
    {
    }
}