/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.IO;

namespace PaiMengLauncher.Helpers;

/// <summary>
/// Builds the command line used when a verified in-app update hands control to
/// the installer. The installed directory is passed explicitly because the
/// launcher supports custom locations; the relaunch flag is handled by the
/// installer's [Run] check after a silent in-place upgrade.
/// </summary>
internal static class UpdateInstallerLaunch
{
    public static string BuildArguments(string installDirectory)
    {
        if (string.IsNullOrWhiteSpace(installDirectory))
            throw new ArgumentException("The installation directory is required.", nameof(installDirectory));

        if (!Path.IsPathFullyQualified(installDirectory))
            throw new ArgumentException("The installation directory must be absolute.", nameof(installDirectory));
        string normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(installDirectory));

        // /NORESTART avoids a reboot prompt; /CLOSEAPPLICATIONS and the explicit
        // outgoing-process exit release files before the installer's grace delay.
        return $"/DIR=\"{normalized}\" /SILENT /SP- /CLOSEAPPLICATIONS /FORCECLOSEAPPLICATIONS /NORESTART /RELAUNCH=1";
    }
}
