/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

namespace PaiMengLauncher.Services;

public sealed class GachaAuthKeyException(string message, int? returnCode = null, bool requiresReLogin = false)
    : Exception(message)
{
    public int? ReturnCode
    {
        get;
    } = returnCode;

    public bool RequiresReLogin => requiresReLogin;
}