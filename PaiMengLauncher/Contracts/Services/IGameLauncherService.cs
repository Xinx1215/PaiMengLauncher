/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using PaiMengLauncher.Services;

namespace PaiMengLauncher.Contracts.Services
{
    public interface IGameLauncherService
    {
        bool IsGamePathSelected();
        string GetGamePath();
        Task SaveGamePathAsync(string path);
        Task<bool> GetUseInjectionAsync();
        Task SetUseInjectionAsync(bool useInjection);

        Task<string> GetCustomLaunchParametersAsync();
        Task SetCustomLaunchParametersAsync(string parameters);
        Task<bool> GetIsCustomLaunchParametersEnabledAsync();
        Task SetIsCustomLaunchParametersEnabledAsync(bool enabled);

        Task<bool> GetUsingHoyolabAccountAsync();
        Task SetUsingHoyolabAccountAsync(bool value);

        Task<LaunchResult> LaunchGameAsync(CancellationToken cancellationToken = default);
        Task StopBetterGIAsync();
    }
}