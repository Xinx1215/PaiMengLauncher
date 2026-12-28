/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

namespace PaiMengLauncher.Messages
{
    public class GamePathChangedMessage
    {
        public string GamePath
        {
            get;
        }

        public GamePathChangedMessage(string path) => GamePath = path;
    }
}