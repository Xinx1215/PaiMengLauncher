/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using PaiMengLauncher.Helpers;

namespace PaiMengLauncher.Services
{
    public static class MemoryOptimizationService
    {
        public const string IsEnabledSettingKey = "IsMemoryReleaseEnabled";

        private static int _activeLowLevelHookCount;
        private static int _isFlushing;

        public static bool HasActiveLowLevelHook => Volatile.Read(ref _activeLowLevelHookCount) > 0;

        public static IDisposable RegisterActiveLowLevelHook()
        {
            Interlocked.Increment(ref _activeLowLevelHookCount);
            return new LowLevelHookLease();
        }

        [DllImport("kernel32.dll")]
        private static extern bool SetProcessWorkingSetSize(IntPtr process, int minimumWorkingSetSize,
            int maximumWorkingSetSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GetCurrentProcess();

        /// <summary>
        /// Reclaims unused managed memory. Gentle mode never waits for finalizers or trims the working set,
        /// and is used while the game is running so the launcher does not introduce periodic frame-time spikes.
        /// </summary>
        public static void FlushMemory(bool gentle = false)
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT)
            {
                return;
            }

            // Timers/suspension and an explicit request can coincide. Only one cleanup should compete
            // with the game or input at a time; a newer request does not queue behind a long-running one.
            if (Interlocked.Exchange(ref _isFlushing, 1) != 0)
            {
                return;
            }

            try
            {
                if (gentle || HasActiveLowLevelHook)
                {
                    // Avoid blocking Gen2 GC and working-set eviction while the game is running or
                    // WH_KEYBOARD_LL/WH_MOUSE_LL hooks are active. Trimming during play causes page faults and input/render stalls.
                    GC.Collect(2, GCCollectionMode.Optimized, blocking: false, compacting: false);
                    DebugLog.Info("MemoryOptimizationService",
                        gentle
                            ? "Game running; used non-blocking GC and skipped working-set trim"
                            : "Low-level input hook active; used non-blocking GC and skipped working-set trim");
                    return;
                }

                GC.Collect(2, GCCollectionMode.Aggressive, true, true);
                GC.WaitForPendingFinalizers();
                GC.Collect(0, GCCollectionMode.Forced, true);
                SetProcessWorkingSetSize(GetCurrentProcess(), -1, -1);
            }
            catch (Exception ex)
            {
                DebugLog.Info("MemoryOptimizationService", $"Memory cleanup error: {ex.Message}");
            }
            finally
            {
                Volatile.Write(ref _isFlushing, 0);
            }
        }

        /// <summary>Runs reclamation off the UI thread so a gen-2 collection never blocks input or rendering.</summary>
        public static System.Threading.Tasks.Task FlushMemoryAsync(bool gentle = false) =>
            System.Threading.Tasks.Task.Run(() => FlushMemory(gentle));

        private sealed class LowLevelHookLease : IDisposable
        {
            private int _disposed;

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0)
                {
                    Interlocked.Decrement(ref _activeLowLevelHookCount);
                }
            }
        }
    }
}
