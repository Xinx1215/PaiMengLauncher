/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

namespace PaiMengLauncher.Views;

public sealed partial class SettingsPage
{
    // The update/predownload card has been removed from Settings.
    // Keep this hook as a no-op for the remaining section lifecycle callers.
    private Task UpdatePredownloadDevVisibilityAsync() => Task.CompletedTask;
}
