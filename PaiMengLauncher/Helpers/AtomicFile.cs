/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Text;

namespace PaiMengLauncher.Helpers;

/// <summary>
/// Writes configuration text beside its destination and replaces it atomically.
/// Writers that perform a read-modify-write also share SyncRoot so quick-FPS
/// hotkeys and the settings page cannot overwrite each other's latest value.
/// </summary>
internal static class AtomicFile
{
    internal static readonly object SyncRoot = new();

    public static void WriteAllText(string path, string content, Encoding? encoding = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string fullPath = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(directory))
            throw new IOException("Destination directory is unavailable.");
        Directory.CreateDirectory(directory);
        string temporary = fullPath + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temporary, content, encoding ?? new UTF8Encoding(false));
            File.Move(temporary, fullPath, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); } catch { }
        }
    }
}
