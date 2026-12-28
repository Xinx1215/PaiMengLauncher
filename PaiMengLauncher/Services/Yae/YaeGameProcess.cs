/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

namespace PaiMengLauncher.Services.Yae;

internal sealed class YaeGameProcess : IDisposable
{
    public uint Id => 0;

    public nint MainThreadHandle => 0;

    public YaeGameProcess(string gameExePath, string dllPath)
    {
        // FxCoreRuntime requires an exported routine to run independently after loading. That is a
        // different execution contract from a plugin DLL. Do not create a loader thread in the
        // game process (or start a disposable clone) to emulate it.
        throw new YaeInjectionException("成就导出所用的独立原生运行时注入已停用；当前版本不会为导出成就向游戏进程注入运行时。");
    }

    public bool IsRunning => false;

    public bool ResumeMainThread() => false;

    public void Kill()
    {
    }

    public void Dispose()
    {
    }
}
