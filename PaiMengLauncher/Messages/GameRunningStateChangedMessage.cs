/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

namespace PaiMengLauncher.Messages
{
    public class GameRunningStateChangedMessage
    {
        public bool IsRunning
        {
            get;
        }

        public GameRunningStateChangedMessage(bool isRunning) => IsRunning = isRunning;
    }
}