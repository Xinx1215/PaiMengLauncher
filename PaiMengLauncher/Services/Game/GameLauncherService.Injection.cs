using System.ComponentModel;
using System.Diagnostics;
using PaiMengLauncher.Helpers;

namespace PaiMengLauncher.Services;

public partial class GameLauncherService
{
    private LaunchResult? BlockInjectionForPluginDllConflicts(LaunchFlowLog logBuilder)
    {
        foreach (var quarantined in PluginInjectionGuard.QuarantineRootStrayFiles())
        {
            logBuilder.AppendLine(
                $"[LaunchFlow] Quarantined stray file in plugin root: '{Path.GetFileName(quarantined)}'");
        }

        var conflicts = PluginInjectionGuard.FindDuplicateDllNames(PluginConflictSettings.Read());
        if (conflicts.Count == 0) return null;

        logBuilder.AppendLine($"[LaunchFlow] Found {conflicts.Count} duplicate plugin DLL group(s), injection aborted");
        foreach (var conflict in conflicts)
        {
            logBuilder.AppendLine($"[LaunchFlow] Duplicate plugin DLL name: {conflict.DllName}");
            foreach (var candidate in conflict.Candidates)
            {
                logBuilder.AppendLine(
                    $"[LaunchFlow] Candidate DLL: '{candidate.FilePath}' (modified: {candidate.LastWriteTime:yyyy-MM-dd HH:mm:ss})");
            }
        }

        if (_registrySnapshot.HasSnapshot)
        {
            try
            {
                _registrySnapshot.RestoreSnapshot();
                logBuilder.AppendLine("[LaunchFlow] Registry snapshot restored");
            }
            catch (Exception ex)
            {
                logBuilder.AppendLine($"[LaunchFlow] Registry snapshot restore failed: {ex.Message}");
            }
        }

        return new LaunchResult
        {
            Success = false,
            ErrorMessage = "PluginDllConflict_Message".GetLocalized(),
            DetailLog = logBuilder.ToString(),
            PluginDllConflicts = conflicts
        };
    }

    private async Task<(bool Started, string? Failure)> LaunchViaElevatedProcessAsync(string gameExePath,
        string dllPath, int configMask, string arguments, LaunchFlowLog log, CancellationToken cancellationToken)
    {
        try
        {
            var currentExe = Process.GetCurrentProcess().MainModule?.FileName ?? Environment.ProcessPath;
            if (string.IsNullOrEmpty(currentExe))
            {
                log.AppendLine("[LaunchFlow] Error: launcher executable path unavailable");
                return (false, null);
            }

            var psi = new ProcessStartInfo
            {
                FileName = currentExe,
                Arguments = BuildElevatedArgumentString(gameExePath, arguments),
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = Path.GetDirectoryName(currentExe)
            };

            log.AppendLine("[LaunchFlow] Starting elevated injection process");

            ElevatedInjectionResultFile.Clear();

            // A cancelled elevated helper can already have created a suspended or resumed game.
            // Remember pre-existing game instances so rollback only touches processes from this launch.
            var previousGamePids = new HashSet<int>();
            var gameProcessName = Path.GetFileNameWithoutExtension(gameExePath);
            try
            {
                foreach (var existing in Process.GetProcessesByName(gameProcessName))
                {
                    using (existing)
                    {
                        previousGamePids.Add(existing.Id);
                    }
                }
            }
            catch (Exception ex)
            {
                log.AppendLine($"[LaunchFlow] Could not snapshot existing game processes: {ex.Message}");
            }

            var launchStartedAt = DateTime.UtcNow;
            using var process = Process.Start(psi);
            if (process == null)
            {
                log.AppendLine("[LaunchFlow] Error: failed to start elevated injection process");
                return (false, null);
            }

            try
            {
                await process.WaitForExitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                log.AppendLine("[LaunchFlow] Launch cancelled by user, terminating elevated injection process");
                try
                {
                    if (!process.HasExited)
                    {
                        // The game is created by this helper. Terminate the whole tree first so cancellation
                        // cannot leave a newly launched game suspended behind a dead helper.
                        process.Kill(entireProcessTree: true);
                        await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3));
                    }
                }
                catch (Exception killEx)
                {
                    log.AppendLine($"[LaunchFlow] Failed to terminate elevated injection process: {killEx.Message}");
                }

                try
                {
                    foreach (var candidate in Process.GetProcessesByName(gameProcessName))
                    {
                        using (candidate)
                        {
                            if (previousGamePids.Contains(candidate.Id)) continue;
                            try
                            {
                                if (candidate.HasExited || candidate.StartTime.ToUniversalTime() < launchStartedAt.AddSeconds(-1))
                                    continue;
                                candidate.Kill(entireProcessTree: true);
                                log.AppendLine($"[LaunchFlow] Terminated newly launched game process after cancellation (PID {candidate.Id})");
                            }
                            catch (Exception candidateEx)
                            {
                                log.AppendLine($"[LaunchFlow] Failed to terminate new game process PID {candidate.Id}: {candidateEx.Message}");
                            }
                        }
                    }
                }
                catch (Exception rollbackEx)
                {
                    log.AppendLine($"[LaunchFlow] Failed to inspect game processes during cancellation rollback: {rollbackEx.Message}");
                }

                return (false, null);
            }

            log.AppendLine($"[LaunchFlow] Elevated injection process exited (code: {process.ExitCode})");

            if (process.ExitCode == 0)
            {
                return (true, null);
            }

            var failureMessage = ElevatedInjectionResultFile.Consume();
            if (!string.IsNullOrWhiteSpace(failureMessage))
            {
                log.AppendLine($"[LaunchFlow] Injection failure: {failureMessage}");
            }

            return (false, failureMessage);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            log.AppendLine("[LaunchFlow] Elevation cancelled by user");
            return (false, null);
        }
        catch (Exception ex)
        {
            log.AppendLine($"[LaunchFlow] Elevated injection process failed: {ex.Message}");
            return (false, null);
        }
    }
}
