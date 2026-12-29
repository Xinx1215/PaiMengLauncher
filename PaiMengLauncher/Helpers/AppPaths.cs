/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace PaiMengLauncher.Helpers;

public static class AppPaths
{
    public static string RootDir
    {
        get;
    } = ResolveRootDir();

    private static string ResolveRootDir()
    {
        var overrideDir = Environment.GetEnvironmentVariable("FUFU_LAUNCHER_DATA_ROOT");
        if (!string.IsNullOrWhiteSpace(overrideDir))
        {
            return Path.GetFullPath(overrideDir);
        }

        // 派蒙启动器的独立数据目录：不占用原版数据，也不放在程序安装目录内
        // （安装目录内的数据在更新/卸载时会被清理，首次启动校验也不允许）。
        var newRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PaiMengLauncherWhite");
        var legacyRoot = GetLegacyRootDir();
        if (!Directory.Exists(newRoot) && Directory.Exists(legacyRoot))
        {
            try
            {
                Directory.Move(legacyRoot, newRoot);
            }
            catch (Exception ex)
            {
                // If migration is blocked, keep using the legacy root so an upgrade
                // never silently presents an empty profile.
                System.Diagnostics.Debug.WriteLine($"[AppPaths] Root migration failed: {ex.Message}");
                return legacyRoot;
            }
        }

        return newRoot;
    }

    private static string GetLegacyRootDir()
    {
        // Upgrade compatibility only: this was the pre-PaiMengLauncher data root.
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Fufu" + "LauncherWhite");
    }

    public static string SettingsDir => Path.Combine(RootDir, "Settings");

    private static string _dataDir;
    private static string _cacheDir;

    public static string DataDir => _dataDir;
    public static string CacheDir => _cacheDir;

    private static string PathsConfigFile => Path.Combine(SettingsDir, "paths.json");

    public static string LocalSettingsDb => Path.Combine(DataDir, "LocalSettings.db");
    public static string GameAccountsFile => Path.Combine(DataDir, "game_accounts.json");
    public static string GachaDataFile => Path.Combine(DataDir, "gacha_data.json");
    public static string MetadataDb => Path.Combine(DataDir, "metadata.db");

    public static string GamePlayTimeFile => Path.Combine(DataDir, "game_play_time.json");

    public static string LegacyFufuConfigFile => Path.Combine(DataDir, "FufuConfig.cfg");


    public static string InventoryCacheFile => Path.Combine(DataDir, "inventory_cache.json");
    public static string MiHoYoDeviceFile => Path.Combine(DataDir, "mihoyo_device.json");
    public static string ServerCacheDir => Path.Combine(CacheDir, "ServerCache");
    public static string VerifyCacheDir => Path.Combine(CacheDir, "VerifyCache");
    public static string PluginPresetsDir => Path.Combine(DataDir, "PluginPresets");
    static AppPaths()
    {
        _dataDir = Path.Combine(RootDir, "Data");
        _cacheDir = Path.Combine(RootDir, "Cache");
    }

    public static bool IsFirstRun
    {
        get;
        private set;
    }

    public static string? MissingDataDir
    {
        get;
        private set;
    }

    public static string? MissingCacheDir
    {
        get;
        private set;
    }

    public static bool HasMissingPaths => MissingDataDir != null || MissingCacheDir != null;

    public static void EnsureDirectories()
    {
        Directory.CreateDirectory(SettingsDir);
        LoadCustomPaths();

        var defaultData = Path.Combine(RootDir, "Data");
        var defaultCache = Path.Combine(RootDir, "Cache");

        if (!Directory.Exists(_dataDir) && !string.Equals(_dataDir, defaultData, StringComparison.OrdinalIgnoreCase))
        {
            MissingDataDir = _dataDir;
            DebugLog.Info("AppPaths", $"[AppPaths] Data directory missing: {_dataDir}");
        }

        if (!Directory.Exists(_cacheDir) && !string.Equals(_cacheDir, defaultCache, StringComparison.OrdinalIgnoreCase))
        {
            MissingCacheDir = _cacheDir;
            DebugLog.Info("AppPaths", $"[AppPaths] Cache directory missing: {_cacheDir}");
        }

        ValidateOrFallbackDataDir();
        ValidateOrFallbackCacheDir();

        IsFirstRun = !File.Exists(PathsConfigFile) && !File.Exists(LocalSettingsDb);

        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(CacheDir);

        if (IsFirstRun)
        {
            try
            {
                WritePathsConfig(_dataDir, _cacheDir);
            }
            catch (Exception ex)
            {
                DebugLog.Info("AppPaths", $"[AppPaths] Failed to create paths.json: {ex.Message}");
            }

            return;
        }

        if (!string.Equals(defaultData, _dataDir, StringComparison.OrdinalIgnoreCase)
            && Directory.Exists(defaultData)
            && !ArePathsOverlapping(defaultData, _dataDir))
        {
            if (MoveDirectoryContents(defaultData, _dataDir))
                TryDeleteEmptyDirectory(defaultData);
        }

        if (!string.Equals(defaultCache, _cacheDir, StringComparison.OrdinalIgnoreCase)
            && Directory.Exists(defaultCache)
            && !ArePathsOverlapping(defaultCache, _cacheDir))
        {
            if (MoveDirectoryContents(defaultCache, _cacheDir))
                TryDeleteEmptyDirectory(defaultCache);
        }

        MigrateOldFiles();
    }

    public static void FinalizeFirstRun()
    {
        IsFirstRun = false;
    }

    public static bool SaveCustomPaths(string newDataDir, string newCacheDir)
    {
        var oldDataDir = _dataDir;
        var oldCacheDir = _cacheDir;
        var plans = new List<DirectoryMigrationPlan>();

        try
        {
            Directory.CreateDirectory(newDataDir);
            Directory.CreateDirectory(newCacheDir);

            // SQLite keeps closed connections in its pool, which also keeps the
            // database file open. Release them before taking the migration snapshot.
            ClearSqliteConnectionPools();

            if (!TryCreateMigrationPlan(oldDataDir, newDataDir, out var dataPlan)
                || !TryCreateMigrationPlan(oldCacheDir, newCacheDir, out var cachePlan))
            {
                return false;
            }

            plans.Add(dataPlan);
            plans.Add(cachePlan);

            // Copy both directories before changing any authoritative path. A source
            // file is not deleted during this phase, so a failure leaves all original
            // data available even if only part of the copy succeeded.
            foreach (var plan in plans)
            {
                CopyMigrationPlan(plan);
            }

            WritePathsConfig(newDataDir, newCacheDir);

            // From here on the new directories are authoritative. Cleanup failures
            // only leave stale copies in the old directories; they must not undo a
            // successfully committed switch or make the new data appear missing.
            _dataDir = newDataDir;
            _cacheDir = newCacheDir;
            Environment.SetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER",
                Path.Combine(_cacheDir, "WebView2Data"));

            ClearSqliteConnectionPools();
            foreach (var plan in plans)
            {
                DeleteMigratedSourceFiles(plan);
            }

            TryDeleteEmptyDirectory(oldDataDir);
            TryDeleteEmptyDirectory(oldCacheDir);
            return true;
        }
        catch (Exception ex)
        {
            RollbackMigrationPlans(plans);
            DebugLog.Info("AppPaths", $"[AppPaths] Custom path migration failed: {ex.Message}");
            return false;
        }
    }

    private sealed class DirectoryMigrationPlan
    {
        public string SourceDir { get; init; } = string.Empty;
        public string DestDir { get; init; } = string.Empty;
        public List<(string RelativePath, string SourceFile, string DestFile, bool NeedsCopy)> Files { get; } = new();
        public List<string> CreatedFiles { get; } = new();
        public List<string> CreatedDirectories { get; } = new();
    }

    private static void ClearSqliteConnectionPools()
    {
        try
        {
            SqliteConnection.ClearAllPools();
        }
        catch (Exception ex)
        {
            DebugLog.Info("AppPaths", $"[AppPaths] Failed to clear SQLite pools: {ex.Message}");
        }
    }

    private static bool TryCreateMigrationPlan(string sourceDir, string destDir,
        out DirectoryMigrationPlan plan)
    {
        plan = new DirectoryMigrationPlan { SourceDir = sourceDir, DestDir = destDir };
        try
        {
            if (PathsAreEqual(sourceDir, destDir) || !Directory.Exists(sourceDir))
                return true;

            // Moving a directory into itself (or its parent) would make the active
            // path overlap the old data. Keep the original paths instead of hiding it.
            if (ArePathsOverlapping(sourceDir, destDir))
            {
                DebugLog.Info("AppPaths",
                    $"[AppPaths] Skipping unsafe migration: source and target overlap {sourceDir} <-> {destDir}");
                return false;
            }

            foreach (var sourceFile in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
            {
                var relativePath = Path.GetRelativePath(sourceDir, sourceFile);
                var destFile = Path.Combine(destDir, relativePath);
                if (Directory.Exists(destFile))
                {
                    DebugLog.Info("AppPaths", $"[AppPaths] Migration conflict; source preserved: {sourceFile}");
                    return false;
                }

                if (File.Exists(destFile))
                {
                    // A previous attempt may have copied this file before failing.
                    // Identical copies are safe to reuse, but never overwrite differing data.
                    if (!FilesAreIdentical(sourceFile, destFile))
                    {
                        DebugLog.Info("AppPaths", $"[AppPaths] Migration conflict; source preserved: {sourceFile}");
                        return false;
                    }

                    plan.Files.Add((relativePath, sourceFile, destFile, false));
                }
                else
                {
                    plan.Files.Add((relativePath, sourceFile, destFile, true));
                }
            }

            return true;
        }
        catch (Exception ex)
        {
            DebugLog.Info("AppPaths", $"[AppPaths] Failed to inspect migration {sourceDir} -> {destDir}: {ex.Message}");
            return false;
        }
    }

    private static bool PathsAreEqual(string path1, string path2)
    {
        try
        {
            return string.Equals(NormalizeDirectory(path1), NormalizeDirectory(path2),
                StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static bool FilesAreIdentical(string sourceFile, string destFile)
    {
        var sourceInfo = new FileInfo(sourceFile);
        var destInfo = new FileInfo(destFile);
        if (sourceInfo.Length != destInfo.Length)
            return false;

        using var source = new FileStream(sourceFile, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        using var dest = new FileStream(destFile, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        return SHA256.HashData(source).AsSpan().SequenceEqual(SHA256.HashData(dest));
    }

    private static void CopyMigrationPlan(DirectoryMigrationPlan plan)
    {
        foreach (var file in plan.Files)
        {
            if (!file.NeedsCopy)
                continue;

            EnsureDirectoryTracked(Path.GetDirectoryName(file.DestFile)!, plan.CreatedDirectories);
            File.Copy(file.SourceFile, file.DestFile, false);
            plan.CreatedFiles.Add(file.DestFile);

            // Verify the complete copy before paths.json can point at it.
            if (!FilesAreIdentical(file.SourceFile, file.DestFile))
                throw new IOException($"Migration verification failed: {file.SourceFile}");
        }
    }

    private static void EnsureDirectoryTracked(string directory, List<string> createdDirectories)
    {
        if (Directory.Exists(directory))
            return;

        var missing = new Stack<string>();
        for (var current = directory; !string.IsNullOrEmpty(current) && !Directory.Exists(current);
             current = Path.GetDirectoryName(current))
        {
            missing.Push(current);
        }

        while (missing.Count > 0)
        {
            var current = missing.Pop();
            Directory.CreateDirectory(current);
            createdDirectories.Add(current);
        }
    }

    private static void RollbackMigrationPlans(List<DirectoryMigrationPlan> plans)
    {
        foreach (var plan in plans)
        {
            foreach (var createdFile in plan.CreatedFiles)
            {
                try
                {
                    if (File.Exists(createdFile))
                        File.Delete(createdFile);
                }
                catch (Exception ex)
                {
                    DebugLog.Info("AppPaths", $"[AppPaths] Rollback could not remove {createdFile}: {ex.Message}");
                }
            }

            for (var i = plan.CreatedDirectories.Count - 1; i >= 0; i--)
            {
                try
                {
                    var directory = plan.CreatedDirectories[i];
                    if (Directory.Exists(directory) && Directory.GetFileSystemEntries(directory).Length == 0)
                        Directory.Delete(directory, false);
                }
                catch (Exception ex)
                {
                    DebugLog.Info("AppPaths", $"[AppPaths] Rollback could not remove directory: {ex.Message}");
                }
            }
        }
    }

    private static void DeleteMigratedSourceFiles(DirectoryMigrationPlan plan)
    {
        foreach (var file in plan.Files)
        {
            try
            {
                if (File.Exists(file.SourceFile))
                    File.Delete(file.SourceFile);
            }
            catch (Exception ex)
            {
                // The verified copy is now active. Leaving a stale source file behind
                // is harmless and must not make the successful directory switch fail.
                DebugLog.Info("AppPaths", $"[AppPaths] Migrated file cleanup skipped {file.SourceFile}: {ex.Message}");
            }
        }

        try
        {
            if (!Directory.Exists(plan.SourceDir) || !Directory.Exists(plan.DestDir))
                return;

            var subDirectories = Directory.GetDirectories(plan.SourceDir, "*", SearchOption.AllDirectories)
                .OrderByDescending(path => path.Length);
            foreach (var directory in subDirectories)
            {
                if (Directory.GetFileSystemEntries(directory).Length == 0)
                    Directory.Delete(directory, false);
            }
        }
        catch (Exception ex)
        {
            DebugLog.Info("AppPaths", $"[AppPaths] Migrated directory cleanup skipped: {ex.Message}");
        }
    }

    private static void TryDeleteEmptyDirectory(string dir)
    {
        try
        {
            if (Directory.Exists(dir) && Directory.GetFileSystemEntries(dir).Length == 0)
                Directory.Delete(dir, false);
        }
        catch
        {
        }
    }

    private static void WritePathsConfig(string dataDir, string cacheDir)
    {
        Directory.CreateDirectory(SettingsDir);
        var config = new Dictionary<string, string>
        {
            ["DataDir"] = dataDir,
            ["CacheDir"] = cacheDir
        };
        var tempFile = PathsConfigFile + ".tmp";
        try
        {
            File.WriteAllText(tempFile, JsonSerializer.Serialize(config), new UTF8Encoding(false));
            File.Move(tempFile, PathsConfigFile, true);
        }
        finally
        {
            try
            {
                if (File.Exists(tempFile))
                    File.Delete(tempFile);
            }
            catch
            {
            }
        }
    }

    public static string? ValidateCustomPaths(string dataPath, string cachePath)
    {
        var dataLabel = "AgreementPage_UserDataDir".GetLocalized();
        var cacheLabel = "AgreementPage_CacheDir".GetLocalized();

        if (string.IsNullOrWhiteSpace(dataPath))
            return string.Format("StoragePath_Error_Empty".GetLocalized(), dataLabel);

        if (string.IsNullOrWhiteSpace(cachePath))
            return string.Format("StoragePath_Error_Empty".GetLocalized(), cacheLabel);

        var dataError = TryNormalizeDirectory(dataPath, dataLabel, out var fullData);
        if (dataError != null)
            return dataError;

        var cacheError = TryNormalizeDirectory(cachePath, cacheLabel, out var fullCache);
        if (cacheError != null)
            return cacheError;

        if (string.Equals(fullData, fullCache, StringComparison.OrdinalIgnoreCase))
            return string.Format("StoragePath_Error_Same".GetLocalized(), dataLabel, cacheLabel, dataPath);

        if (fullData.StartsWith(fullCache, StringComparison.OrdinalIgnoreCase)
            || fullCache.StartsWith(fullData, StringComparison.OrdinalIgnoreCase))
            return string.Format("StoragePath_Error_Nested".GetLocalized(), dataLabel, dataPath, cacheLabel, cachePath);

        var appDir = NormalizeDirectory(AppContext.BaseDirectory);
        var appDirDisplay =
            AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        if (fullData.StartsWith(appDir, StringComparison.OrdinalIgnoreCase))
            return string.Format("StoragePath_Error_UnderAppDir".GetLocalized(), dataLabel, dataPath, appDirDisplay);

        if (fullCache.StartsWith(appDir, StringComparison.OrdinalIgnoreCase))
            return string.Format("StoragePath_Error_UnderAppDir".GetLocalized(), cacheLabel, cachePath, appDirDisplay);

        if (appDir.StartsWith(fullData, StringComparison.OrdinalIgnoreCase))
            return string.Format("StoragePath_Error_ParentOfAppDir".GetLocalized(), dataLabel, dataPath, appDirDisplay);

        if (appDir.StartsWith(fullCache, StringComparison.OrdinalIgnoreCase))
            return string.Format("StoragePath_Error_ParentOfAppDir".GetLocalized(), cacheLabel, cachePath,
                appDirDisplay);

        if (string.Equals(Path.GetPathRoot(dataPath), fullData, StringComparison.OrdinalIgnoreCase))
            return string.Format("StoragePath_Error_DriveRoot".GetLocalized(), dataLabel, dataPath);

        if (string.Equals(Path.GetPathRoot(cachePath), fullCache, StringComparison.OrdinalIgnoreCase))
            return string.Format("StoragePath_Error_DriveRoot".GetLocalized(), cacheLabel, cachePath);

        return null;
    }

    private static string? TryNormalizeDirectory(string path, string label, out string normalized)
    {
        try
        {
            normalized = NormalizeDirectory(path);
            return null;
        }
        catch (Exception ex)
        {
            normalized = string.Empty;
            return string.Format("StoragePath_Error_Invalid".GetLocalized(), label, path, ex.Message);
        }
    }

    private static string NormalizeDirectory(string path)
    {
        return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
               + Path.DirectorySeparatorChar;
    }

    private static bool ArePathsOverlapping(string path1, string path2)
    {
        try
        {
            var full1 = NormalizeDirectory(path1);
            var full2 = NormalizeDirectory(path2);
            return full1.StartsWith(full2, StringComparison.OrdinalIgnoreCase)
                   || full2.StartsWith(full1, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return true;
        }
    }

    private static bool IsSubdirectoryOf(string candidate, string parent)
    {
        var fullCandidate = NormalizeDirectory(candidate);
        var fullParent = NormalizeDirectory(parent);
        return fullCandidate.StartsWith(fullParent, StringComparison.OrdinalIgnoreCase);
    }

    private static bool MoveDirectoryContents(string sourceDir, string destDir)
    {
        bool allSuccess = true;
        try
        {
            if (!Directory.Exists(sourceDir)) return true;

            if (IsSubdirectoryOf(destDir, sourceDir))
            {
                DebugLog.Info("AppPaths",
                    $"[AppPaths] Aborting migration: target is a subdirectory of source {sourceDir} -> {destDir}");
                return false;
            }

            Directory.CreateDirectory(destDir);

            foreach (var file in Directory.GetFiles(sourceDir, "*", SearchOption.TopDirectoryOnly))
            {
                var destFile = Path.Combine(destDir, Path.GetFileName(file));
                try
                {
                    if (File.Exists(destFile))
                    {
                        // Never delete the only remaining copy just because a file with
                        // the same name already exists at the destination. Preserve both
                        // sides and report the conflict so the caller keeps the old paths.
                        allSuccess = false;
                        DebugLog.Info("AppPaths", $"[AppPaths] Migration conflict; source preserved: {file}");
                        continue;
                    }

                    File.Copy(file, destFile, false);
                    if (File.Exists(destFile))
                    {
                        File.Delete(file);
                    }
                }
                catch (Exception ex)
                {
                    allSuccess = false;
                    DebugLog.Info("AppPaths", $"[AppPaths] Failed to migrate file {file}: {ex.Message}");
                }
            }

            foreach (var dir in Directory.GetDirectories(sourceDir, "*", SearchOption.TopDirectoryOnly))
            {
                var fullDir = Path.GetFullPath(dir);
                var fullDest = Path.GetFullPath(destDir);
                if (string.Equals(fullDir.TrimEnd(Path.DirectorySeparatorChar),
                        fullDest.TrimEnd(Path.DirectorySeparatorChar),
                        StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var destSubDir = Path.Combine(destDir, Path.GetFileName(dir));
                if (!MoveDirectoryContents(dir, destSubDir))
                    allSuccess = false;
            }

            try
            {
                if (Directory.GetFileSystemEntries(sourceDir).Length == 0)
                    Directory.Delete(sourceDir, false);
            }
            catch
            {
            }
        }
        catch (Exception ex)
        {
            allSuccess = false;
            DebugLog.Info("AppPaths", $"[AppPaths] Failed to migrate directory {sourceDir} -> {destDir}: {ex.Message}");
        }

        return allSuccess;
    }

    private static void LoadCustomPaths()
    {
        try
        {
            if (!File.Exists(PathsConfigFile)) return;
            var json = File.ReadAllText(PathsConfigFile);
            var config = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
            if (config == null) return;
            if (config.TryGetValue("DataDir", out var d) && !string.IsNullOrWhiteSpace(d))
                _dataDir = d;
            if (config.TryGetValue("CacheDir", out var c) && !string.IsNullOrWhiteSpace(c))
                _cacheDir = c;

            // Paths stored by older builds may point inside the renamed root.
            // They moved together with the root directory.
            var legacyRoot = GetLegacyRootDir();
            if (!string.Equals(RootDir, legacyRoot, StringComparison.OrdinalIgnoreCase))
            {
                _dataDir = RemapLegacyRoot(_dataDir, legacyRoot, RootDir);
                _cacheDir = RemapLegacyRoot(_cacheDir, legacyRoot, RootDir);
            }
        }
        catch (Exception ex)
        {
            DebugLog.Info("AppPaths", $"[AppPaths] Failed to read custom paths: {ex.Message}");
        }
    }

    private static string RemapLegacyRoot(string path, string legacyRoot, string newRoot)
    {
        if (string.IsNullOrWhiteSpace(path))
            return path;

        var trimmedLegacy = legacyRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!path.StartsWith(trimmedLegacy, StringComparison.OrdinalIgnoreCase))
            return path;

        if (path.Length > trimmedLegacy.Length &&
            path[trimmedLegacy.Length] != Path.DirectorySeparatorChar &&
            path[trimmedLegacy.Length] != Path.AltDirectorySeparatorChar)
            return path;

        return newRoot + path.Substring(trimmedLegacy.Length);
    }


    private static void ValidateOrFallbackDataDir()
    {
        if (string.IsNullOrWhiteSpace(_dataDir))
        {
            _dataDir = Path.Combine(RootDir, "Data");
        }

        try
        {
            Directory.CreateDirectory(_dataDir);

            var probe = Path.Combine(_dataDir, $".write_test_{Environment.ProcessId}.tmp");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
        }
        catch (Exception ex)
        {
            var defaultData = Path.Combine(RootDir, "Data");
            DebugLog.Info("AppPaths",
                $"[AppPaths] Data directory unavailable, fell back to default: {_dataDir} -> {defaultData} ({ex.Message})");
            MissingDataDir = _dataDir;
            _dataDir = defaultData;

            try
            {
                Directory.CreateDirectory(_dataDir);
            }
            catch (Exception fallbackEx)
            {
                DebugLog.Info("AppPaths", $"[AppPaths] Failed to create default data directory: {fallbackEx.Message}");
            }
        }
    }

    private static void ValidateOrFallbackCacheDir()
    {
        if (string.IsNullOrWhiteSpace(_cacheDir))
        {
            _cacheDir = Path.Combine(RootDir, "Cache");
        }

        try
        {
            Directory.CreateDirectory(_cacheDir);

            var probe = Path.Combine(_cacheDir, $".write_test_{Environment.ProcessId}.tmp");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
        }
        catch (Exception ex)
        {
            var defaultCache = Path.Combine(RootDir, "Cache");
            DebugLog.Info("AppPaths",
                $"[AppPaths] Cache directory unavailable, fell back to default: {_cacheDir} -> {defaultCache} ({ex.Message})");
            MissingCacheDir = _cacheDir;
            _cacheDir = defaultCache;

            try
            {
                Directory.CreateDirectory(_cacheDir);
            }
            catch (Exception fallbackEx)
            {
                DebugLog.Info("AppPaths", $"[AppPaths] Failed to create default cache directory: {fallbackEx.Message}");
            }
        }
    }

    private static void MigrateOldFiles()
    {
        string oldAppDataDir = Path.Combine(RootDir, "ApplicationData");
        MoveFileIfExists(Path.Combine(oldAppDataDir, "LocalSettings.db"), LocalSettingsDb);

        MoveFileIfExists(Path.Combine(RootDir, "game_accounts.json"), GameAccountsFile);

        string docsFufu = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "fufu");
        if (Directory.Exists(docsFufu))
        {
            MoveFileIfExists(Path.Combine(docsFufu, "gacha_data.json"), GachaDataFile);
            MoveFileIfExists(Path.Combine(docsFufu, "metadata.db"), MetadataDb);
            if (!File.Exists(GamePlayTimeFile))
            {
                MoveFileIfExists(Path.Combine(docsFufu, "FufuConfig.cfg"), LegacyFufuConfigFile);
            }
        }

        string exeDir = AppContext.BaseDirectory;


        MoveFileIfExists(Path.Combine(exeDir, "Data", "inventory_cache.json"), InventoryCacheFile);
        MoveFileIfExists(Path.Combine(exeDir, "browser_config.json"), Path.Combine(DataDir, "browser_config.json"));
        MoveFileIfExists(Path.Combine(exeDir, "user.config.json"), Path.Combine(DataDir, "user.config.json"));

        try
        {
            foreach (var file in Directory.GetFiles(exeDir, "config_*.json"))
            {
                string dest = Path.Combine(DataDir, Path.GetFileName(file));
                MoveFileIfExists(file, dest);
            }

            foreach (var file in Directory.GetFiles(exeDir, "display_*.json"))
            {
                string dest = Path.Combine(DataDir, Path.GetFileName(file));
                MoveFileIfExists(file, dest);
            }
        }
        catch (Exception ex)
        {
            DebugLog.Info("AppPaths", $"[AppPaths] Failed to migrate wildcard files: {ex.Message}");
        }
    }

    private static void MoveFileIfExists(string source, string destination)
    {
        try
        {
            if (File.Exists(source) && !File.Exists(destination))
            {
                string? dir = Path.GetDirectoryName(destination);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.Move(source, destination);
            }
        }
        catch (Exception ex)
        {
            DebugLog.Info("AppPaths", $"[AppPaths] Migration failed {source}: {ex.Message}");
        }
    }
}
