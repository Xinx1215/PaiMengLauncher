using System.Runtime.InteropServices;
using System.Text;

namespace PaiMengLauncher.Services.Interop;

/// <summary>Small, self-contained module bridge used for early process initialisation.</summary>
internal static partial class ModuleBridge
{
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int DAlloc(nint process, ref nint address, nint zeroBits, ref nuint size, uint type, uint protect);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int DWrite(nint process, nint address, nint buffer, nuint size, out nuint written);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int DFree(nint process, ref nint address, ref nuint size, uint type);

    private const string Ntdll = "NC4+NjZ0PjY2";
    private const string Kernel = "MT8oND82aWh0PjY2";
    private const string AllocName = "FC4bNjY1OTsuPwwzKC4vOzYXPzc1KCM=";
    private const string WriteName = "FC4NKDMuPwwzKC4vOzYXPzc1KCM=";
    private const string FreeName = "FC4cKD8/DDMoLi87Nhc/NzUoIw==";
    private const string LibraryName = "FjU7PhYzOCg7KCMN";

    private static readonly nint KernelHandle = NativeLibrary.Load(Text(Kernel));
    private static readonly nint NtdllHandle = NativeLibrary.Load(Text(Ntdll));

    private static string Text(string token)
    {
        var bytes = Convert.FromBase64String(token);
        for (var i = 0; i < bytes.Length; i++) bytes[i] ^= 0x5A;
        return Encoding.ASCII.GetString(bytes);
    }

    private static T Api<T>(nint module, string token) where T : Delegate
    {
        var address = NativeLibrary.GetExport(module, Text(token));
        if (address == 0) throw new EntryPointNotFoundException();
        return Marshal.GetDelegateForFunctionPointer<T>(address);
    }

    /// <summary>Reads an export RVA directly from the PE image without mapping the image locally.</summary>
    public static uint ExportRva(string libraryPath, string exportName)
    {
        try
        {
            var data = File.ReadAllBytes(libraryPath);
            var pe = BitConverter.ToInt32(data, 0x3C);
            if (pe <= 0 || pe + 0x100 >= data.Length || BitConverter.ToUInt32(data, pe) != 0x00004550) return 0;
            var sections = BitConverter.ToUInt16(data, pe + 6);
            var optional = pe + 24;
            var magic = BitConverter.ToUInt16(data, optional);
            var directories = optional + (magic == 0x20B ? 112 : 96);
            var exportRva = BitConverter.ToUInt32(data, directories);
            if (exportRva == 0) return 0;

            var sectionTable = optional + BitConverter.ToUInt16(data, pe + 20);
            int Offset(uint rva)
            {
                for (var i = 0; i < sections; i++)
                {
                    var s = sectionTable + i * 40;
                    var virtualAddress = BitConverter.ToUInt32(data, s + 12);
                    var virtualSize = BitConverter.ToUInt32(data, s + 8);
                    var rawSize = BitConverter.ToUInt32(data, s + 16);
                    var raw = BitConverter.ToUInt32(data, s + 20);
                    var extent = Math.Max(virtualSize, rawSize);
                    if (rva >= virtualAddress && rva < virtualAddress + extent)
                        return checked((int)(raw + (rva - virtualAddress)));
                }
                return -1;
            }

            var export = Offset(exportRva);
            if (export < 0 || export + 40 > data.Length) return 0;
            var functionCount = BitConverter.ToUInt32(data, export + 20);
            var nameCount = BitConverter.ToUInt32(data, export + 24);
            var functions = Offset(BitConverter.ToUInt32(data, export + 28));
            var names = Offset(BitConverter.ToUInt32(data, export + 32));
            var ordinals = Offset(BitConverter.ToUInt32(data, export + 36));
            if (functions < 0 || names < 0 || ordinals < 0) return 0;

            for (var i = 0; i < nameCount && i < 65536; i++)
            {
                var nameRva = BitConverter.ToUInt32(data, names + i * 4);
                var at = Offset(nameRva);
                if (at < 0 || at >= data.Length) continue;
                var end = Array.IndexOf(data, (byte)0, at);
                if (end < 0 || end - at != exportName.Length) continue;
                if (!data.AsSpan(at, end - at).SequenceEqual(Encoding.ASCII.GetBytes(exportName))) continue;
                var ordinal = BitConverter.ToUInt16(data, ordinals + i * 2);
                if (ordinal >= functionCount) return 0;
                return BitConverter.ToUInt32(data, functions + ordinal * 4);
            }
        }
        catch
        {
            // Malformed or inaccessible images are treated as having no matching export.
        }
        return 0;
    }
}
