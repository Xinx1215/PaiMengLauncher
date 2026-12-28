/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using PaiMengLauncher.Contracts.Services;

namespace PaiMengLauncher.Services
{
    /// <summary>Telemetry is removed from this offline build and is always disabled.</summary>
    public static class TelemetryOptIn
    {
        public const string ConfirmedKey = LocalSettingsService.IsTelemetryOptInConfirmedKey;

        public static async Task<bool> ResolveEnabledAsync(ILocalSettingsService settings)
        {
            try
            {
                // Clear a choice saved by an older build so it cannot opt the user back in later.
                await settings.TrySaveSettingAsync(LocalSettingsService.IsTelemetryEnabledKey, false);
                await settings.TrySaveSettingAsync(ConfirmedKey, false);
            }
            catch
            {
                // The runtime behavior remains disabled even if old preferences are read-only.
            }

            return false;
        }

        public static async Task SaveUserChoiceAsync(ILocalSettingsService settings, bool enabled)
        {
            try
            {
                await settings.TrySaveSettingAsync(LocalSettingsService.IsTelemetryEnabledKey, false);
                await settings.TrySaveSettingAsync(ConfirmedKey, false);
            }
            catch
            {
                // No telemetry state is consumed, so a failed opt-out write does not re-enable it.
            }
        }
    }
}
