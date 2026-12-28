using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace PaiMengLauncher.Services.Interop;

internal static partial class ModuleBridge
{
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int DProtect(nint process, ref nint address, ref nuint size, uint newProtect, out uint oldProtect);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int DRead(nint process, nint address, nint buffer, nuint size, out nuint read);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int DGetContext(nint thread, nint context);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int DSetContext(nint thread, nint context);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int DSuspendThread(nint thread, out uint previousCount);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int DResumeThread(nint thread, out uint previousCount);

    private const string ProtectName = "FC4KKDUuPzkuDDMoLi87Nhc/NzUoIw==";
    private const string ReadName = "FC4IPzs+DDMoLi87Nhc/NzUoIw==";
    private const string GetContextName = "FC4dPy4ZNTQuPyIuDjIoPzs+";
    private const string SetContextName = "FC4JPy4ZNTQuPyIuDjIoPzs+";
    private const string SuspendThreadName = "FC4JLykqPzQ+DjIoPzs+";
    private const string ResumeThreadName = "FC4IPykvNz8OMig/Oz4=";
    private const string ContinueName = "FC4ZNTQuMzQvPw==";
    private const string LastErrorName = "HT8uFjspLh8oKDUo";

    private const int X64ContextSize = 0x4D0;
    private const int ContextFlagsOffset = 0x30;
    private const int ContextFlags = 0x0010000B;
    private const int RipOffset = 0xF8;
    private const int RspOffset = 0x98;
    private const int ControlSize = 0x200;
    private const int ContextOffset = 0x200;
    private const int ResultsOffset = 0x20;
    private const int MaximumModules = 32;
    private const uint MemCommitReserve = 0x3000;
    private const uint MemRelease = 0x8000;
    private const uint PageReadWrite = 0x04;
    private const uint PageExecuteRead = 0x20;
    private const int BootstrapTimeoutMs = 30000;
    private const int ExitConfirmationTimeoutMs = 5000;

    /// <summary>
    /// Loads all modules on the target's existing main thread. No remote thread is created.
    /// The saved startup context is restored through NtContinue before the image entry point runs.
    /// On failure after resume, the caller must terminate the returned process (LauncherService does).
    /// </summary>
    public static IReadOnlyList<nint> BootstrapLibraries(nint process, nint mainThread, uint pid,
        IReadOnlyList<string> libraryPaths)
    {
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64)
            throw new PlatformNotSupportedException("Threadless bootstrap requires an x64 launcher.");
        if (process == 0 || mainThread == 0 || pid == 0) throw new ArgumentException("Invalid process or thread handle.");
        if (!IsWow64Process2(process, out var targetMachine, out var nativeMachine) ||
            targetMachine != 0 || nativeMachine != 0x8664)
            throw new PlatformNotSupportedException(
                $"Threadless bootstrap requires a native AMD64 target (process machine 0x{targetMachine:X4}, host 0x{nativeMachine:X4}).");
        if (libraryPaths.Count > MaximumModules) throw new ArgumentOutOfRangeException(nameof(libraryPaths));

        var paths = libraryPaths.Select(Path.GetFullPath).ToList();
        foreach (var path in paths)
        {
            if (!File.Exists(path) || !path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                throw new FileNotFoundException("Invalid bootstrap module path.", path);
        }

        var alloc = Api<DAlloc>(NtdllHandle, AllocName);
        var write = Api<DWrite>(NtdllHandle, WriteName);
        var free = Api<DFree>(NtdllHandle, FreeName);
        var protect = Api<DProtect>(NtdllHandle, ProtectName);
        var read = Api<DRead>(NtdllHandle, ReadName);
        var getContext = Api<DGetContext>(NtdllHandle, GetContextName);
        var setContext = Api<DSetContext>(NtdllHandle, SetContextName);
        var suspend = Api<DSuspendThread>(NtdllHandle, SuspendThreadName);
        var resume = Api<DResumeThread>(NtdllHandle, ResumeThreadName);

        // The process was created suspended. If there is nothing to load, only the normal resume is needed.
        if (paths.Count == 0)
        {
            var plain = resume(mainThread, out _);
            if (plain < 0) throw new InvalidOperationException($"Unable to resume initial thread: 0x{plain:X8}");
            return Array.Empty<nint>();
        }

        nint remote = 0;
        nuint allocationSize = 0;
        nint localBlob = 0;
        nint localContext = 0;
        nint localControl = 0;
        var started = false;
        var released = false;

        try
        {
            localContext = Marshal.AllocHGlobal(X64ContextSize + 16);
            var context = (localContext + 15) & ~(nint)15;
            Marshal.Copy(new byte[X64ContextSize], 0, context, X64ContextSize);
            Marshal.WriteInt32(context, ContextFlagsOffset, ContextFlags);
            var status = getContext(mainThread, context);
            if (status < 0) throw new InvalidOperationException($"Read startup context failed: 0x{status:X8}");

            var originalContext = new byte[X64ContextSize];
            Marshal.Copy(context, originalContext, 0, X64ContextSize);
            var originalRip = BitConverter.ToInt64(originalContext, RipOffset);
            var originalRsp = BitConverter.ToInt64(originalContext, RspOffset);
            if (originalRip == 0 || originalRsp == 0)
                throw new InvalidOperationException("The initial thread context is incomplete.");

            // Lay out data pages and a separate executable page. The native page is RX, never RWX.
            var pathBlobs = paths.Select(path => Encoding.Unicode.GetBytes(path + "\0")).ToArray();
            var cursor = ContextOffset + X64ContextSize;
            cursor = Align(cursor + RandomNumberGenerator.GetInt32(0, 4) * 16, 16);
            var pathOffsets = new int[paths.Count];
            for (var i = 0; i < paths.Count; i++)
            {
                pathOffsets[i] = cursor;
                cursor += pathBlobs[i].Length;
            }
            cursor = Align(cursor + 16 + RandomNumberGenerator.GetInt32(0, 8) * 16, 16);
            var codeOffset = Align(cursor, 0x1000);
            var estimate = Align(codeOffset + 768 + paths.Count * 320, 0x1000);

            var requested = (nuint)estimate;
            status = alloc(process, ref remote, 0, ref requested, MemCommitReserve, PageReadWrite);
            if (status < 0 || remote == 0) throw new InvalidOperationException($"Allocate bootstrap image failed: 0x{status:X8}");
            allocationSize = requested;
            if (allocationSize < (nuint)estimate) throw new InvalidOperationException("Bootstrap allocation was truncated.");

            var load = NativeLibrary.GetExport(KernelHandle, Text(LibraryName));
            var continueAddress = NativeLibrary.GetExport(NtdllHandle, Text(ContinueName));
            var lastError = NativeLibrary.GetExport(KernelHandle, Text(LastErrorName));
            if (load == 0 || continueAddress == 0 || lastError == 0)
                throw new EntryPointNotFoundException("Bootstrap runtime exports are incomplete.");

            var codeAddress = remote + codeOffset;
            var code = BuildBootstrapCode(remote, codeOffset, paths.Count, pathOffsets, load, continueAddress, lastError);
            if (codeOffset + code.Length > (int)allocationSize)
                throw new InvalidOperationException("Bootstrap image exceeded its allocation.");

            var blob = new byte[(int)allocationSize];
            Buffer.BlockCopy(originalContext, 0, blob, ContextOffset, X64ContextSize);
            for (var i = 0; i < paths.Count; i++)
                Buffer.BlockCopy(pathBlobs[i], 0, blob, pathOffsets[i], pathBlobs[i].Length);
            Buffer.BlockCopy(code, 0, blob, codeOffset, code.Length);
            BitConverter.GetBytes((uint)1).CopyTo(blob, 0); // state: running

            localBlob = Marshal.AllocHGlobal(blob.Length);
            Marshal.Copy(blob, 0, localBlob, blob.Length);
            status = write(process, remote, localBlob, (nuint)blob.Length, out var written);
            if (status < 0 || written != (nuint)blob.Length)
                throw new InvalidOperationException($"Write bootstrap image failed: 0x{status:X8}, {written}/{blob.Length}");

            var protectAddress = codeAddress;
            nuint protectLength = (nuint)Align(code.Length, 0x1000);
            status = protect(process, ref protectAddress, ref protectLength, PageExecuteRead, out var oldProtect);
            if (status < 0 || protectAddress != codeAddress)
                throw new InvalidOperationException($"Protect bootstrap code failed: 0x{status:X8}");

            Marshal.Copy(originalContext, 0, context, X64ContextSize);
            Marshal.WriteInt64(context, RipOffset, codeAddress);
            status = setContext(mainThread, context);
            if (status < 0) throw new InvalidOperationException($"Set startup context failed: 0x{status:X8}");

            status = resume(mainThread, out var previousSuspendCount);
            if (status < 0) throw new InvalidOperationException($"Resume bootstrap thread failed: 0x{status:X8}");
            started = true;
            if (previousSuspendCount != 1)
                throw new InvalidOperationException($"Unexpected initial thread suspend count: {previousSuspendCount}");

            localControl = Marshal.AllocHGlobal(ControlSize);
            Marshal.Copy(new byte[ControlSize], 0, localControl, ControlSize);
            var clock = Stopwatch.StartNew();
            while (true)
            {
                status = read(process, remote, localControl, ControlSize, out var got);
                if (status < 0 || got < ControlSize)
                    throw new InvalidOperationException($"Target exited or became unreadable during bootstrap: 0x{status:X8}");
                var state = unchecked((uint)Marshal.ReadInt32(localControl, 0));
                if (state == 1)
                {
                    if (clock.ElapsedMilliseconds > BootstrapTimeoutMs)
                        throw new TimeoutException($"Initial-thread bootstrap timed out after {BootstrapTimeoutMs} ms.");
                    Thread.Sleep(8);
                    continue;
                }
                if (state == 3)
                {
                    var error = Marshal.ReadInt32(localControl, 4);
                    var failed = -1;
                    for (var i = 0; i < paths.Count; i++)
                        if (Marshal.ReadInt64(localControl, ResultsOffset + i * 8) == 0)
                        {
                            failed = i;
                            break;
                        }
                    var detail = error == 0 ? "unknown loader error" : new Win32Exception(error).Message + $" (Win32 {error})";
                    var name = failed >= 0 ? Path.GetFileName(paths[failed]) : "module list";
                    throw new InvalidOperationException($"Bootstrap load failed for '{name}': {detail}");
                }
                if (state != 2) throw new InvalidOperationException($"Invalid bootstrap state: 0x{state:X8}");
                break;
            }

            var bases = new nint[paths.Count];
            for (var i = 0; i < bases.Length; i++)
            {
                var value = Marshal.ReadInt64(localControl, ResultsOffset + i * 8);
                if (value == 0) throw new InvalidOperationException($"Bootstrap returned no base for '{Path.GetFileName(paths[i])}'.");
                bases[i] = (nint)value;
            }

            // The context was copied onto the target's own stack before state=2. Once the initial
            // thread is outside our mapping it can never return to the private code/data pages.
            var confirm = Stopwatch.StartNew();
            while (true)
            {
                status = suspend(mainThread, out var priorSuspends);
                if (status < 0) throw new InvalidOperationException($"Suspend for bootstrap cleanup failed: 0x{status:X8}");
                var leftMapping = false;
                var cleanupStatus = 0;
                var contextStatus = 0;
                try
                {
                    Marshal.Copy(new byte[X64ContextSize], 0, context, X64ContextSize);
                    Marshal.WriteInt32(context, ContextFlagsOffset, ContextFlags);
                    contextStatus = getContext(mainThread, context);
                    if (contextStatus >= 0)
                    {
                        var rip = Marshal.ReadInt64(context, RipOffset);
                        leftMapping = rip < (long)remote || rip >= (long)(remote + (nint)allocationSize);
                        if (leftMapping)
                        {
                            var releaseAddress = remote;
                            nuint releaseSize = 0;
                            cleanupStatus = free(process, ref releaseAddress, ref releaseSize, MemRelease);
                            if (cleanupStatus >= 0) released = true;
                        }
                    }
                }
                finally
                {
                    var resumeStatus = resume(mainThread, out _);
                    if (resumeStatus < 0 && status >= 0)
                        throw new InvalidOperationException($"Resume after bootstrap cleanup failed: 0x{resumeStatus:X8}");
                }
                // A just-resumed loader thread can briefly be in a kernel transition for which
                // NtGetContextThread returns STATUS_UNSUCCESSFUL. The mapping is still retained;
                // resume it and retry. Never free code while its departure is unconfirmed.
                if (contextStatus < 0)
                {
                    if (confirm.ElapsedMilliseconds > ExitConfirmationTimeoutMs)
                        throw new TimeoutException($"Target context remained unavailable after bootstrap: 0x{contextStatus:X8}");
                    Thread.Sleep(1);
                    continue;
                }
                if (leftMapping)
                {
                    if (cleanupStatus < 0) throw new InvalidOperationException($"Release bootstrap image failed: 0x{cleanupStatus:X8}");
                    break;
                }
                if (confirm.ElapsedMilliseconds > ExitConfirmationTimeoutMs)
                    throw new TimeoutException("The target did not leave the bootstrap mapping in time.");
                Thread.Sleep(1);
            }

            // An independent module-table check prevents reporting a non-zero register value as success.
            using var owner = Process.GetProcessById((int)pid);
            var observed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (ProcessModule module in owner.Modules)
                if (module.FileName is { Length: > 0 } name) observed.Add(Path.GetFullPath(name));
            for (var i = 0; i < paths.Count; i++)
                if (!observed.Contains(paths[i]))
                    throw new InvalidOperationException($"Module was not observable after bootstrap: {Path.GetFileName(paths[i])}");
            return bases;
        }
        finally
        {
            if (localControl != 0) Marshal.FreeHGlobal(localControl);
            if (localBlob != 0) Marshal.FreeHGlobal(localBlob);
            if (localContext != 0) Marshal.FreeHGlobal(localContext);
            if (remote != 0 && !started && !released)
            {
                var releaseAddress = remote;
                nuint releaseSize = 0;
                free(process, ref releaseAddress, ref releaseSize, MemRelease);
            }
        }
    }

    private static int Align(int value, int alignment) => (value + alignment - 1) & -alignment;

    private static byte[] BuildBootstrapCode(nint remote, int codeOffset, int moduleCount, int[] pathOffsets,
        nint loadLibrary, nint ntContinue, nint getLastError)
    {
        var code = new List<byte>(512);
        var failures = new List<int>();
        var control = (ulong)(remote + 0);
        var contextAddress = (ulong)(remote + ContextOffset);

        void Emit(params byte[] values) => code.AddRange(values);
        void Imm64(ulong value) => Emit(BitConverter.GetBytes(value));
        void Junk()
        {
            var count = RandomNumberGenerator.GetInt32(0, 4);
            for (var i = 0; i < count; i++)
            {
                switch (RandomNumberGenerator.GetInt32(0, 4))
                {
                    case 0: Emit(0x90); break;
                    case 1: Emit(0x66, 0x90); break;
                    case 2: Emit(0x0F, 0x1F, 0x00); break;
                    default: Emit(0x0F, 0x1F, 0x40, 0x00); break;
                }
            }
        }

        Junk();
        // Reserve a private region on the real main stack for a copy of the saved CONTEXT.
        Emit(0x48, 0x81, 0xEC); Emit(BitConverter.GetBytes(0x800u + (uint)RandomNumberGenerator.GetInt32(0, 8) * 0x100));
        Emit(0x48, 0x83, 0xE4, 0xF0);                    // and rsp, -16
        Emit(0x49, 0x89, 0xE4);                          // mov r12, rsp
        Emit(0x48, 0xBE); Imm64(contextAddress);         // mov rsi, original context
        Emit(0x48, 0x89, 0xE7);                          // mov rdi, rsp
        Emit(0xB9); Emit(BitConverter.GetBytes((uint)(X64ContextSize / 8)));
        Emit(0xF3, 0x48, 0xA5);                          // rep movsq
        Emit(0x48, 0x81, 0xEC); Emit(BitConverter.GetBytes(0x200u));
        Emit(0x49, 0xBF); Imm64(control);                // r15 = control block
        Junk();

        foreach (var pathOffset in pathOffsets)
        {
            Emit(0x48, 0xB9); Imm64((ulong)(remote + pathOffset)); // rcx = UTF-16 path
            Emit(0x48, 0xB8); Imm64((ulong)loadLibrary);           // rax = LoadLibraryW
            Emit(0xFF, 0xD0);                                       // call rax
            Junk();
            Emit(0x49, 0x89, 0x87); Emit(BitConverter.GetBytes((uint)(ResultsOffset + failures.Count * 8))); // store base
            Emit(0x48, 0x85, 0xC0);                                // test rax, rax
            Emit(0x0F, 0x84);
            failures.Add(code.Count);
            Emit(new byte[4]);
            Junk();
        }

        // Success record is published only after the context has been copied to target-owned stack.
        Emit(0x41, 0xC7, 0x07); Emit(BitConverter.GetBytes(2u));
        Emit(0x4C, 0x89, 0xE1);                          // mov rcx, r12
        Emit(0x31, 0xD2);                                // xor edx, edx
        Emit(0x48, 0xB8); Imm64((ulong)ntContinue);
        Emit(0xFF, 0xE0);                                // jmp rax

        var failure = code.Count;
        Emit(0x48, 0xB8); Imm64((ulong)getLastError);
        Emit(0xFF, 0xD0);                                // call rax
        Emit(0x41, 0x89, 0x47, 0x04);                    // mov [r15+4], eax
        Emit(0x41, 0xC7, 0x07); Emit(BitConverter.GetBytes(3u));
        Emit(0xF3, 0x90);                                // pause
        Emit(0xEB, 0xFC);                                // stay parked until the parent terminates us

        foreach (var slot in failures)
        {
            var delta = failure - (slot + 4);
            var bytes = BitConverter.GetBytes(delta);
            for (var i = 0; i < 4; i++) code[slot + i] = bytes[i];
        }
        return code.ToArray();
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWow64Process2(nint process, out ushort processMachine, out ushort nativeMachine);
}
