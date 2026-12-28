/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Runtime.InteropServices;
using PaiMengLauncher.Helpers;
using PaiMengLauncher.Services.Interop;
using PaiMengLauncher.Services.Yae;

namespace PaiMengLauncher.Services
{
    public interface ILauncherService
    {
        bool ValidateGamePath(string gamePath);
        bool ValidateDllPath(string dllPath);
        int LaunchGameAndInject(string gamePath, string dllPath, string commandLineArgs, out string errorMessage,
            out int processId);
        string GetDefaultDllPath();
        void UpdateConfig(string gamePath, bool hideQuestBanner, bool disableDamageText, bool useTouchScreen,
            bool disableEventCameraMove, bool removeTeamProgress, bool redirectCombineEntry,
            bool resin106, bool resin201, bool resin107009, bool resin107012, bool resin220007);
    }

    public enum LauncherDllLoadError
    {
        None,
        FileNotFound,
        LoadFailed,
        Exception
    }

    /// <summary>
    /// Managed launch bridge. The optional payload stays on disk only as a normal asset; it is mapped
    /// through the process bridge after the image has been created in the suspended state.
    /// </summary>
    public class LauncherService : ILauncherService
    {
        private const string DllName = "Launcher.dll";

        public static bool IsLauncherDllLoaded { get; private set; }
        public static LauncherDllLoadError DllLoadError { get; private set; } = LauncherDllLoadError.None;

        private static string DefaultPath => Path.Combine(AppContext.BaseDirectory, DllName);

        public bool ValidateGamePath(string gamePath)
        {
            return !string.IsNullOrWhiteSpace(gamePath) && File.Exists(gamePath) &&
                   string.Equals(Path.GetExtension(gamePath), ".exe", StringComparison.OrdinalIgnoreCase);
        }

        public bool ValidateDllPath(string dllPath)
        {
            return !string.IsNullOrWhiteSpace(dllPath) && File.Exists(dllPath) &&
                   string.Equals(Path.GetExtension(dllPath), ".dll", StringComparison.OrdinalIgnoreCase);
        }

        public int LaunchGameAndInject(string gamePath, string dllPath, string commandLineArgs, out string errorMessage,
            out int processId) =>
            LaunchGameAndInject(gamePath, string.IsNullOrWhiteSpace(dllPath) ? Array.Empty<string>() : new[] { dllPath },
                commandLineArgs, out errorMessage, out processId);

        public int LaunchGameAndInject(string gamePath, IReadOnlyList<string> dllPaths, string commandLineArgs,
            out string errorMessage, out int processId)
        {
            errorMessage = string.Empty;
            processId = 0;
            if (!ValidateGamePath(gamePath))
            {
                errorMessage = "Invalid game path.";
                return 1;
            }

            var modules = dllPaths.Where(path => !string.IsNullOrWhiteSpace(path))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (modules.Any(path => !ValidateDllPath(path)))
            {
                errorMessage = "Invalid module path.";
                return 1;
            }

            var startup = new YaeNative.StartupInfoW { cb = (uint)Marshal.SizeOf<YaeNative.StartupInfoW>() };
            var fullCommand = $"\"{gamePath}\"";
            if (!string.IsNullOrWhiteSpace(commandLineArgs)) fullCommand += " " + commandLineArgs;
            var workDir = Path.GetDirectoryName(gamePath) ?? AppContext.BaseDirectory;

            if (!YaeNative.CreateProcessW(gamePath, fullCommand, 0, 0, false, 0x4, 0, workDir, ref startup,
                    out var info))
            {
                errorMessage = Marshal.GetLastPInvokeErrorMessage();
                return 2;
            }

            try
            {
                // The loader runs on the already-existing startup thread. It restores the original
                // CONTEXT and entry point, then resumes the image without creating a remote thread.
                var bases = ModuleBridge.BootstrapLibraries(info.hProcess, info.hThread, info.dwProcessId, modules);
                var loaded = modules.Select((module, index) =>
                    $"'{Path.GetFileName(module)}'@0x{(ulong)bases[index]:X}").ToList();
                DebugLog.Info("LauncherService", $"[LauncherService] Threadless bootstrap mapped {loaded.Count} module(s): {string.Join(", ", loaded)}");
                processId = (int)info.dwProcessId;
                return 0;
            }
            catch (Exception ex)
            {
                errorMessage = ex.Message;
                YaeNative.TerminateProcess(info.hProcess, 1);
                return 3;
            }
            finally
            {
                YaeNative.CloseHandle(info.hThread);
                YaeNative.CloseHandle(info.hProcess);
            }
        }

        public string GetDefaultDllPath() => DefaultPath;

        public void UpdateConfig(string gamePath, bool hideQuestBanner, bool disableDamageText, bool useTouchScreen,
            bool disableEventCameraMove, bool removeTeamProgress, bool redirectCombineEntry,
            bool resin106, bool resin201, bool resin107009, bool resin107012, bool resin220007)
        {
            // Runtime options are kept by the individual managed plugin configuration.
        }
    }
}
