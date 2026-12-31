/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Diagnostics.Tracing.Session;
using PaiMengLauncher.Helpers;

namespace PaiMengLauncher.Services
{
    public class FpsOverlayService
    {
        private static FpsOverlayService _instance;
        public static FpsOverlayService Instance => _instance ??= new FpsOverlayService();

        private readonly object _lifecycleLock = new();
        private bool _isRunning;
        private int _runVersion;
        private IntPtr _overlayHwnd = IntPtr.Zero;
        private Thread? _overlayThread;
        private Thread? _statsThread;
        private Thread? _etwThread;
        // Each overlay window owns its font. A generation that is shutting down must never
        // delete a GDI object that a newly started overlay has already begun using.
        private readonly System.Collections.Concurrent.ConcurrentDictionary<IntPtr, IntPtr> _overlayFonts = new();
        private long _lastFrameTimestamp;

        private int _targetPid = 0;
        private int _samplingActive = 0;
        private TraceEventSession? _etwSession;

        private int _currentFps = 0;
        private int _etwFrameCount = 0;
        // 0 = attaching, 1 = receiving DXGI events, 2 = unavailable.  A zero frame
        // count is meaningful only after the ETW monitor has actually subscribed.
        private int _etwState = EtwUnavailable;
        private float _currentCpu = 0;
        private float _currentGpu = 0;

        private const int EtwStarting = 0;
        private const int EtwReady = 1;
        private const int EtwUnavailable = 2;

        private readonly string _logFilePath = Path.Combine(AppContext.BaseDirectory, "fps_overlay_debug.log");


        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr CreateWindowEx(uint dwExStyle, string lpClassName, string lpWindowName,
            uint dwStyle, int x, int y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance,
            IntPtr lpParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateFont(int cHeight, int cWidth, int cEscapement, int cOrientation, int cWeight,
            uint bItalic, uint bUnderline, uint bStrikeOut, uint iCharSet, uint iOutPrecision, uint iClipPrecision,
            uint iQuality, uint iPitchAndFamily, string pszFaceName);

        [DllImport("gdi32.dll")]
        private static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr ho);

        [DllImport("gdi32.dll")]
        private static extern uint SetTextColor(IntPtr hdc, int crColor);

        [DllImport("gdi32.dll")]
        private static extern int SetBkMode(IntPtr hdc, int iBkMode);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateSolidBrush(uint crColor);

        [DllImport("user32.dll")]
        private static extern bool DrawText(IntPtr hDC, string lpString, int nCount, ref RECT lpRect, uint uFormat);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern ushort RegisterClassEx(ref WNDCLASSEX lpwcx);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool UnregisterClass(string lpClassName, IntPtr hInstance);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern IntPtr DefWindowProc(IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern sbyte GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

        [DllImport("user32.dll")]
        private static extern bool TranslateMessage(ref MSG lpMsg);

        [DllImport("user32.dll")]
        private static extern IntPtr DispatchMessage(ref MSG lpMsg);

        [DllImport("user32.dll")]
        private static extern IntPtr SetTimer(IntPtr hWnd, IntPtr nIDEvent, uint uElapse, IntPtr lpTimerFunc);

        [DllImport("user32.dll")]
        private static extern bool KillTimer(IntPtr hWnd, IntPtr uIDEvent);

        [DllImport("user32.dll")]
        private static extern IntPtr BeginPaint(IntPtr hwnd, out PAINTSTRUCT lpPaint);

        [DllImport("user32.dll")]
        private static extern bool EndPaint(IntPtr hWnd, ref PAINTSTRUCT lpPaint);

        [DllImport("user32.dll")]
        private static extern bool InvalidateRect(IntPtr hWnd, IntPtr lpRect, bool bErase);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        [DllImport("user32.dll")]
        private static extern void PostQuitMessage(int nExitCode);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetSystemTimes(out FILETIME lpIdleTime, out FILETIME lpKernelTime,
            out FILETIME lpUserTime);


        private const uint WS_EX_LAYERED = 0x00080000;
        private const uint WS_EX_TRANSPARENT = 0x00000020;
        private const uint WS_EX_TOPMOST = 0x00000008;
        private const uint WS_EX_TOOLWINDOW = 0x00000080;
        private const uint WS_EX_NOACTIVATE = 0x08000000;
        private const uint WS_POPUP = 0x80000000;
        private const uint WS_VISIBLE = 0x10000000;
        private const uint LWA_COLORKEY = 0x00000001;
        private const uint COLOR_KEY_BLACK = 0x00000000;
        private const int TRANSPARENT = 1;
        private const int OverlayLeft = 16;
        private const int OverlayTop = 16;
        private const int OverlayWidth = 300;
        private const int OverlayHeight = 112;

        private const uint WM_DESTROY = 0x0002;
        private const uint WM_PAINT = 0x000F;
        private const uint WM_CLOSE = 0x0010;
        private const uint WM_TIMER = 0x0113;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left, Top, Right, Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public int pt_x;
            public int pt_y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PAINTSTRUCT
        {
            public IntPtr hdc;
            public bool fErase;
            public RECT rcPaint;
            public bool fRestore;
            public bool fIncUpdate;

            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
            public byte[] rgbReserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WNDCLASSEX
        {
            public uint cbSize;
            public uint style;
            public IntPtr lpfnWndProc;
            public int cbClsExtra;
            public int cbWndExtra;
            public IntPtr hInstance;
            public IntPtr hIcon;
            public IntPtr hCursor;
            public IntPtr hbrBackground;
            public string lpszMenuName;
            public string lpszClassName;
            public IntPtr hIconSm;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FILETIME
        {
            public uint dwLowDateTime;
            public uint dwHighDateTime;
            public ulong ToUInt64() => ((ulong)dwHighDateTime << 32) | dwLowDateTime;
        }

        private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        private void Log(string message)
        {
            string formattedMessage = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}";
            DebugLog.Info("FpsOverlayService", formattedMessage);
            try
            {
                File.AppendAllText(_logFilePath, formattedMessage + Environment.NewLine);
            }
            catch
            {
            }
        }

        public bool IsAdministrator()
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            WindowsPrincipal principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }

        public void StartOverlay(int targetProcessId)
        {
            if (targetProcessId <= 0) throw new ArgumentOutOfRangeException(nameof(targetProcessId));
            if (!IsAdministrator())
                throw new UnauthorizedAccessException("StartOverlay requires Administrator privileges.");

            int generation;
            lock (_lifecycleLock)
            {
                if (_isRunning)
                {
                    if (_targetPid == targetProcessId || IsTargetAlive(_targetPid)) return;
                    // The previous target exited but the one-second monitor has not
                    // noticed yet. Retire that generation now and bind the new PID
                    // instead of dropping this request.
                    StopOverlay();
                }
                generation = ++_runVersion;
                _isRunning = true;
                _targetPid = targetProcessId;
                Volatile.Write(ref _samplingActive, 0);
                _etwFrameCount = 0;
                Volatile.Write(ref _etwState, EtwStarting);
                _currentFps = 0;
                _currentCpu = 0;
                _currentGpu = 0;
                _overlayHwnd = IntPtr.Zero;
                _etwSession = null;
                _lastFrameTimestamp = Stopwatch.GetTimestamp();

                _overlayThread = new Thread(() => InitializeAndRunOverlay(generation))
                {
                    IsBackground = true,
                    Name = "FpsOverlay.Render"
                };
                _overlayThread.SetApartmentState(ApartmentState.STA);
                _etwThread = new Thread(() => MonitorEtwEvents(generation))
                {
                    IsBackground = true,
                    Name = "FpsOverlay.ETW"
                };
                _statsThread = new Thread(() => MonitorSystemStats(generation))
                {
                    IsBackground = true,
                    Name = "FpsOverlay.Stats"
                };

                try
                {
                    _overlayThread.Start();
                    _etwThread.Start();
                    _statsThread.Start();
                }
                catch
                {
                    _isRunning = false;
                    _runVersion++;
                    throw;
                }
            }
            try { File.WriteAllText(_logFilePath, $"--- Log Initialization (Target PID: {targetProcessId}) ---{Environment.NewLine}"); } catch { }
            Log($"StartOverlay triggered, Target PID: {_targetPid}");
        }

        public void StopOverlay()
        {
            StopOverlayCore(expectedGeneration: null);
        }

        private void StopOverlayIfCurrent(int generation)
        {
            StopOverlayCore(generation);
        }

        private void StopOverlayCore(int? expectedGeneration)
        {
            IntPtr hwnd;
            TraceEventSession? session;
            Thread? overlayThread;
            Thread? etwThread;
            Thread? statsThread;
            lock (_lifecycleLock)
            {
                if (!_isRunning) return;
                if (expectedGeneration.HasValue && _runVersion != expectedGeneration.Value) return;
                _isRunning = false;
                _runVersion++;
                hwnd = _overlayHwnd;
                session = _etwSession;
                overlayThread = _overlayThread;
                etwThread = _etwThread;
                statsThread = _statsThread;
                _targetPid = 0;
            }

            Log("StopOverlay triggered, cleaning up resources.");
            if (hwnd != IntPtr.Zero) PostMessage(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            // Stopping an ETW session can flush provider buffers, and the stats thread may
            // be in its one-second sampling sleep. Both belong off the caller's thread:
            // QuickFpsConfigurationViewModel invokes this synchronously from the UI thread.
            // The generation was already invalidated above, so starting a new overlay never
            // depends on this cleanup worker finishing first.
            _ = Task.Run(() =>
            {
                try
                {
                    session?.Stop();
                }
                catch (Exception ex)
                {
                    Log($"ETW Session cleanup exception: {ex.Message}");
                }

                foreach (var thread in new[] { etwThread, overlayThread, statsThread })
                {
                    if (thread != null && thread != Thread.CurrentThread && thread.IsAlive)
                    {
                        try { thread.Join(500); } catch { }
                    }
                }
            });
        }

        private bool IsCurrentRun(int generation) =>
            Volatile.Read(ref _runVersion) == generation && Volatile.Read(ref _isRunning);

        private static bool IsTargetAlive(int pid)
        {
            if (pid <= 0) return false;
            try
            {
                using var process = Process.GetProcessById(pid);
                return !process.HasExited;
            }
            catch (ArgumentException) { return false; }
            catch (InvalidOperationException) { return false; }
        }

        private static bool IsTargetForeground(int pid)
        {
            if (pid <= 0) return false;
            IntPtr foreground = GetForegroundWindow();
            if (foreground == IntPtr.Zero) return false;
            GetWindowThreadProcessId(foreground, out uint foregroundPid);
            return foregroundPid == (uint)pid;
        }

        private void UpdateOverlayVisibility(int generation, bool active)
        {
            if (!IsCurrentRun(generation)) return;
            IntPtr hwnd = Volatile.Read(ref _overlayHwnd);
            if (hwnd != IntPtr.Zero)
                ShowWindow(hwnd, active ? 4 : 0); // SW_SHOWNOACTIVATE / SW_HIDE
        }

        private void MonitorEtwEvents(int generation)
        {
            Log("ETW DXGI Monitor Thread Started.");
            TraceEventSession? session = null;
            try
            {
                string sessionName = "FufuFpsEtwSession_" + Guid.NewGuid().ToString("N");
                session = new TraceEventSession(sessionName);
                lock (_lifecycleLock)
                {
                    if (!IsCurrentRun(generation)) return;
                    _etwSession = session;
                }
                Guid dxgiProviderId = new Guid("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
                // Subscribe before enabling the provider and publishing Ready. Otherwise
                // the first Present events can be missed while the timer already shows 0.
                session.Source.Dynamic.All += (data) =>
                {
                    try
                    {
                        if (IsCurrentRun(generation) && Volatile.Read(ref _samplingActive) != 0
                            && data.ProcessID == Volatile.Read(ref _targetPid))
                        {
                            if ((int)data.ID == 42 || string.Equals(data.EventName, "DXGIPresent/Start",
                                    StringComparison.OrdinalIgnoreCase))
                            {
                                Interlocked.Increment(ref _etwFrameCount);
                            }
                        }
                    }
                    catch
                    {
                    }
                };
                session.EnableProvider(dxgiProviderId);
                Volatile.Write(ref _etwState, EtwReady);

                session.Source.Process();
            }
            catch (Exception ex)
            {
                if (Volatile.Read(ref _runVersion) == generation)
                {
                    Volatile.Write(ref _etwState, EtwUnavailable);
                    Log($"ETW Monitor initialization failed: {ex.Message}");
                }
            }
            finally
            {
                // Process() can also return because the session was stopped or the
                // provider ended.  Do not leave a stale numeric FPS on screen.
                if (Volatile.Read(ref _runVersion) == generation)
                    Volatile.Write(ref _etwState, EtwUnavailable);
                lock (_lifecycleLock)
                {
                    if (ReferenceEquals(_etwSession, session)) _etwSession = null;
                }
                try { session?.Dispose(); } catch { }
            }

            Log("ETW DXGI Monitor Thread Exited.");
        }

        private void MonitorSystemStats(int generation)
        {
            Log("Hardware Stats Monitor Thread Started.");
            Dictionary<string, PerformanceCounter> gpuCounters = new();
            PerformanceCounterCategory gpuCategory = null;

            ulong lastIdleTime = 0;
            ulong lastSystemTime = 0;

            try
            {
                gpuCategory = new PerformanceCounterCategory("GPU Engine");
                Log("GPU Engine Category initialized.");
            }
            catch (Exception ex)
            {
                Log($"GPU Engine initialization exception (Platform unsupported, GPU will show N/A): {ex.Message}");
            }

            while (IsCurrentRun(generation))
            {
                try
                {
                    var targetPid = Volatile.Read(ref _targetPid);
                    if (targetPid > 0)
                    {
                        using var process = TryGetProcess(targetPid);
                        if (process is null || process.HasExited)
                        {
                            Log("Target process exited, terminating monitor.");
                            StopOverlayIfCurrent(generation);
                            break;
                        }
                    }

                    bool foreground = targetPid > 0 && IsTargetForeground(targetPid);
                    UpdateOverlayVisibility(generation, foreground);
                    lock (_lifecycleLock)
                    {
                        if (IsCurrentRun(generation))
                            Volatile.Write(ref _samplingActive, foreground ? 1 : 0);
                    }
                    if (!foreground)
                    {
                        // Game minimized or another app is in use: do not enumerate
                        // GPU instances, accumulate frames or paint the overlay.
                        lastSystemTime = 0;
                        Thread.Sleep(500);
                        continue;
                    }

                    if (GetSystemTimes(out var idle, out var kernel, out var user))
                    {
                        ulong currentIdleTime = idle.ToUInt64();
                        ulong currentSystemTime = kernel.ToUInt64() + user.ToUInt64();

                        if (lastSystemTime != 0)
                        {
                            ulong systemTimeDiff = currentSystemTime - lastSystemTime;
                            ulong idleTimeDiff = currentIdleTime - lastIdleTime;

                            if (systemTimeDiff > 0)
                            {
                                var cpu = (float)((systemTimeDiff - idleTimeDiff) * 100.0 / systemTimeDiff);
                                if (IsCurrentRun(generation)) _currentCpu = cpu;
                            }
                        }

                        lastIdleTime = currentIdleTime;
                        lastSystemTime = currentSystemTime;
                    }

                    if (gpuCategory != null)
                    {
                        try
                        {
                            var instances = gpuCategory.GetInstanceNames()
                                .Where(x => x.Contains($"pid_{targetPid}_") && x.EndsWith("engtype_3D"))
                                .ToList();

                            float totalGpu = 0;
                            var toRemove = gpuCounters.Keys.Except(instances).ToList();

                            foreach (var key in toRemove)
                            {
                                gpuCounters[key].Dispose();
                                gpuCounters.Remove(key);
                            }

                            foreach (var instance in instances)
                            {
                                if (!gpuCounters.ContainsKey(instance))
                                {
                                    var pc = new PerformanceCounter("GPU Engine", "Utilization Percentage", instance,
                                        true);
                                    gpuCounters[instance] = pc;
                                    totalGpu += pc.NextValue();
                                }
                                else
                                {
                                    totalGpu += gpuCounters[instance].NextValue();
                                }
                            }

                            if (IsCurrentRun(generation)) _currentGpu = totalGpu;
                        }
                        catch
                        {
                            if (IsCurrentRun(generation)) _currentGpu = -1;
                        }
                    }

                    Thread.Sleep(1000);
                }
                catch
                {
                    StopOverlayIfCurrent(generation);
                    break;
                }
            }

            foreach (var pc in gpuCounters.Values) pc.Dispose();
        }

        private void InitializeAndRunOverlay(int generation)
        {
            Log("Window Render Thread Started.");
            string className = "FufuFpsOverlayClass_" + Guid.NewGuid().ToString("N");
            IntPtr instance = Process.GetCurrentProcess().Handle;
            IntPtr brush = IntPtr.Zero;
            IntPtr hwnd = IntPtr.Zero;
            ushort atom = 0;
            var failed = false;
            // Each render thread owns its callback root. The native window procedure remains valid
            // until DestroyWindow/UnregisterClass have completed, even if a later run has started.
            WndProcDelegate wndProc = WndProc;
            try
            {
                brush = CreateSolidBrush(COLOR_KEY_BLACK);
                WNDCLASSEX wndClass = new WNDCLASSEX
                {
                    cbSize = (uint)Marshal.SizeOf(typeof(WNDCLASSEX)),
                    style = 0x0003,
                    lpfnWndProc = Marshal.GetFunctionPointerForDelegate(wndProc),
                    hInstance = instance,
                    lpszClassName = className,
                    hbrBackground = brush
                };

                atom = RegisterClassEx(ref wndClass);
                if (atom == 0)
                {
                    failed = true;
                    Log($"Overlay window class registration failed: {Marshal.GetLastPInvokeErrorMessage()}");
                    return;
                }

                // A compact top-left overlay avoids a full-screen layered surface and its
                // composition cost over the game. WS_EX_NOACTIVATE keeps game focus intact.
                hwnd = CreateWindowEx(
                    WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
                    className, "FufuFpsOverlay", WS_POPUP | WS_VISIBLE,
                    OverlayLeft, OverlayTop, OverlayWidth, OverlayHeight,
                    IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
                if (hwnd == IntPtr.Zero)
                {
                    failed = true;
                    Log($"Overlay window creation failed: {Marshal.GetLastPInvokeErrorMessage()}");
                    return;
                }
                if (!SetLayeredWindowAttributes(hwnd, COLOR_KEY_BLACK, 0, LWA_COLORKEY))
                {
                    failed = true;
                    Log($"Overlay transparency setup failed: {Marshal.GetLastPInvokeErrorMessage()}");
                    return;
                }

                var overlayFont = CreateFont(22, 0, 0, 0, 700, 0, 0, 0, 1, 0, 0, 5, 0, "Consolas");
                if (overlayFont == IntPtr.Zero)
                {
                    failed = true;
                    Log($"Overlay font creation failed: {Marshal.GetLastPInvokeErrorMessage()}");
                    return;
                }
                _overlayFonts[hwnd] = overlayFont;
                lock (_lifecycleLock)
                {
                    if (!IsCurrentRun(generation)) return;
                    _overlayHwnd = hwnd;
                    _lastFrameTimestamp = Stopwatch.GetTimestamp();
                }
                if (!IsTargetForeground(Volatile.Read(ref _targetPid)))
                    ShowWindow(hwnd, 0);
                if (SetTimer(hwnd, (IntPtr)1, 1000, IntPtr.Zero) == IntPtr.Zero)
                {
                    failed = true;
                    Log($"Overlay timer setup failed: {Marshal.GetLastPInvokeErrorMessage()}");
                    return;
                }

                MSG msg;
                while (GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
                {
                    TranslateMessage(ref msg);
                    DispatchMessage(ref msg);
                }
            }
            catch (Exception ex)
            {
                failed = true;
                Log($"Overlay render thread failed: {ex.Message}");
            }
            finally
            {
                lock (_lifecycleLock)
                {
                    if (_overlayHwnd == hwnd) _overlayHwnd = IntPtr.Zero;
                }
                if (hwnd != IntPtr.Zero) DestroyWindow(hwnd);
                if (_overlayFonts.TryRemove(hwnd, out var fontToRelease)) DeleteObject(fontToRelease);
                if (atom != 0) UnregisterClass(className, instance);
                if (brush != IntPtr.Zero) DeleteObject(brush);
                GC.KeepAlive(wndProc);
                Log("Window Render Thread Exited.");
        if (failed) StopOverlayIfCurrent(generation);
            }
        }

        private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            switch (msg)
            {
                case WM_TIMER:
                    if (_overlayHwnd != hWnd) return IntPtr.Zero;
                    var now = Stopwatch.GetTimestamp();
                    if (Volatile.Read(ref _samplingActive) == 0)
                    {
                        Interlocked.Exchange(ref _etwFrameCount, 0);
                        _lastFrameTimestamp = now;
                        _currentFps = 0;
                        return IntPtr.Zero;
                    }
                    var elapsedSeconds = (now - _lastFrameTimestamp) / (double)Stopwatch.Frequency;
                    var frames = Interlocked.Exchange(ref _etwFrameCount, 0);
                    _lastFrameTimestamp = now;
                    if (Volatile.Read(ref _etwState) == EtwReady && elapsedSeconds > 0.05)
                        _currentFps = (int)Math.Round(frames / elapsedSeconds);
                    InvalidateRect(hWnd, IntPtr.Zero, true);
                    return IntPtr.Zero;

                case WM_PAINT:
                    PAINTSTRUCT ps;
                    IntPtr hdc = BeginPaint(hWnd, out ps);
                    if (hdc != IntPtr.Zero)
                    {
                        IntPtr oldFont = _overlayFonts.TryGetValue(hWnd, out var font) ? SelectObject(hdc, font) : IntPtr.Zero;
                        SetBkMode(hdc, TRANSPARENT);
                        SetTextColor(hdc, 0x0000FF00);

                        RECT rect = new RECT { Left = 10, Top = 8, Right = OverlayWidth - 4, Bottom = OverlayHeight - 2 };
                        float gpu = _currentGpu;
                        string gpuText = gpu < 0 ? "N/A" : $"{gpu:F1}%";
                        string fpsText = Volatile.Read(ref _etwState) == EtwReady ? _currentFps.ToString() : "N/A";
                        string text = $"FPS: {fpsText}\nCPU: {_currentCpu:F1}%\nGPU: {gpuText}";
                        DrawText(hdc, text, text.Length, ref rect, 0x0100);
                        if (oldFont != IntPtr.Zero) SelectObject(hdc, oldFont);
                    }
                    EndPaint(hWnd, ref ps);
                    return IntPtr.Zero;

                case WM_DESTROY:
                    KillTimer(hWnd, (IntPtr)1);
                    PostQuitMessage(0);
                    return IntPtr.Zero;
            }

            return DefWindowProc(hWnd, msg, wParam, lParam);
        }

        private static Process? TryGetProcess(int pid)
        {
            try { return Process.GetProcessById(pid); }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
        }
    }
}
