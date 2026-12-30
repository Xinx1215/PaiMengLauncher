/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using PaiMengLauncher.Helpers;
using PaiMengLauncher.Models.GameServer;

namespace PaiMengLauncher.Services.GameServer;

internal sealed record CutsceneAlignmentTarget(
    string RemoteName,
    string StreamingPath,
    string PersistentPath,
    long ExpectedLocalBytes,
    long ExpectedPersistentBytes,
    long AssetSize,
    string AssetHashMd5);

internal sealed record CutsceneAlignmentResult(
    int StubbedCount,
    long ReclaimedBytes,
    string BackupDirectory,
    IReadOnlyList<string> Warnings);

internal sealed record CutsceneAlignmentRestoreItem(string RemoteName, string ExpectedMd5);

/// <summary>
/// 将持久资源清单中的目标条目改为零字节占位条目，并让版本与基准哈希保持一致。
/// 不设置 NTFS 拒绝写入锁；每次修改先做快照，校验失败时自动还原。
/// </summary>
internal static class CutsceneManifestAlignmentService
{
    internal const string EmptyMd5 = "d41d8cd98f00b204e9800998ecf8427e";
    internal const string EmptyHash = "ef46db3751d8e999";

    private const string StagingInfix = ".manifest-align-old-";
    private static readonly UTF8Encoding Utf8NoBom = new(false);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private static readonly HashSet<string> PersistentFixedFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "res_versions_remote", "res_versions_persist",
        "data_versions_remote", "data_versions_persist",
        "silence_data_versions_remote", "silence_data_versions_persist",
        "res_revision", "res_revision_eternal", "audio_revision", "PatchDone",
        "data_revision", "silence_revision",
        "base_revision", "base_res_version_hash", "base_data_version_hash",
        "base_silence_data_version_hash"
    };

    private static readonly string[] SourceManifestNames = ["res_versions_remote", "data_versions_remote", "silence_data_versions_remote"];
    private static readonly string[] RevisionTargets = ["res_revision", "res_revision_eternal", "audio_revision", "PatchDone"];

    private sealed class OriginalEntry
    {
        public string RemoteName { get; set; } = string.Empty;
        public string Line { get; set; } = string.Empty;
        public string Md5 { get; set; } = string.Empty;
        public string Hash { get; set; } = string.Empty;
        public long FileSize { get; set; }
    }

    private sealed class AlignmentState
    {
        public int Schema { get; set; } = 1;
        public string GameDirectory { get; set; } = string.Empty;
        public Dictionary<string, OriginalEntry> Originals { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class StagedOriginalInfo
    {
        public string OriginalPath { get; set; } = string.Empty;
        public string StagedPath { get; set; } = string.Empty;
    }

    private sealed class BackupInfo
    {
        public int Schema { get; set; } = 1;
        public string State { get; set; } = "Prepared";
        public string GameDirectory { get; set; } = string.Empty;
        public string PersistentDirectory { get; set; } = string.Empty;
        public string CreatedAt { get; set; } = string.Empty;
        public List<string> ManagedFiles { get; set; } = [];
        public List<StagedOriginalInfo> StagedOriginals { get; set; } = [];
        public List<string> CreatedStubs { get; set; } = [];
        public List<string> TargetRemoteNames { get; set; } = [];
        public List<string> Warnings { get; set; } = [];
    }

    private sealed class ManifestEntry
    {
        public string RemoteName { get; init; } = string.Empty;
        public string Md5 { get; init; } = string.Empty;
        public string Hash { get; init; } = string.Empty;
        public long FileSize { get; init; }
        public string Line { get; init; } = string.Empty;
        public JsonObject? Json { get; init; }
        public bool IsStub => Md5.Equals(EmptyMd5, StringComparison.OrdinalIgnoreCase)
            && Hash.Equals(EmptyHash, StringComparison.OrdinalIgnoreCase) && FileSize == 0;
    }

    private sealed record ManifestParseResult(Dictionary<string, ManifestEntry> Entries, List<string> Lines);

    private sealed class BackupHandle
    {
        public required string DirectoryPath { get; init; }
        public required string MetadataPath { get; init; }
        public required BackupInfo Info { get; init; }
    }

    internal static string GetWorkDirectory(string gameDir, bool isOversea)
    {
        string normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameDir)).ToLowerInvariant();
        string hash = Convert.ToHexString(SHA256.HashData(Utf8NoBom.GetBytes(normalized)))[..12];
        return Path.Combine(AppPaths.DataDir, "CutsceneManifestAlignment", $"{(isOversea ? "os" : "cn")}_{hash}");
    }

    internal static bool IsZeroPlaceholder(FileInfo file)
    {
        try
        {
            return file.Exists && file.Length == 0
                && (file.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) == 0
                && !file.Name.StartsWith(".", StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    internal static int PatchManifestTextForTest(string text, IEnumerable<string> remoteNames)
    {
        var names = new HashSet<string>(remoteNames, StringComparer.OrdinalIgnoreCase);
        return PatchManifestText(text, names, out _);
    }

    internal static async Task<CutsceneAlignmentResult> ApplyRemovalsAsync(
        CutsceneCatalog catalog,
        IReadOnlyList<CutsceneAlignmentTarget> removals,
        IReadOnlyList<CutsceneAlignmentTarget> placeholders,
        IProgress<GameServerConversionProgress>? progress,
        CancellationToken token)
    {
        string gameDir = Path.GetFullPath(catalog.GameDirectory);
        string persistentRoot = Path.GetFullPath(catalog.PersistentRootDirectory);
        string workRoot = GetWorkDirectory(gameDir, catalog.Scheme.IsOversea);
        ValidateDirectoryChain(persistentRoot, gameDir);
        Directory.CreateDirectory(workRoot);
        ValidateDirectoryChain(workRoot, AppPaths.DataDir);

        RecoverInterruptedTransactions(workRoot, gameDir, persistentRoot);
        ValidateTargets(catalog, removals, placeholders);

        var explicitTargets = removals.ToDictionary(t => t.RemoteName, StringComparer.OrdinalIgnoreCase);
        var allTargets = new Dictionary<string, CutsceneAlignmentTarget>(explicitTargets, StringComparer.OrdinalIgnoreCase);
        foreach (var placeholder in placeholders)
        {
            if (!allTargets.ContainsKey(placeholder.RemoteName))
                allTargets.Add(placeholder.RemoteName, placeholder);
        }
        if (allTargets.Count == 0)
            return new CutsceneAlignmentResult(0, 0, string.Empty, []);

        // A previous committed backup keeps its original lines; when the manifest already contains a
        // synthetic stub there is no way to reconstruct that line except from this state.
        AlignmentState state = LoadState(workRoot, gameDir);
        var stateBefore = CloneState(state);

        foreach (var removal in removals)
            await ValidateRemovalAsync(removal, token).ConfigureAwait(false);

        string P(string name) => Path.Combine(persistentRoot, name);
        string resSourcePath = File.Exists(P("res_versions_remote")) ? P("res_versions_remote") : P("res_versions_persist");
        if (!File.Exists(resSourcePath))
            throw new InvalidDataException("Cutscene_AlignmentInvalidManifest".GetLocalized());

        string resSourceText = File.ReadAllText(resSourcePath, Encoding.UTF8);
        ManifestParseResult resParsed;
        try
        {
            resParsed = ParseManifest(resSourceText);
        }
        catch (JsonException)
        {
            throw new InvalidDataException("Cutscene_AlignmentInvalidManifest".GetLocalized());
        }

        foreach (string remoteName in allTargets.Keys)
        {
            if (!resParsed.Entries.TryGetValue(remoteName, out ManifestEntry? entry))
                throw new InvalidDataException("Cutscene_AlignmentInvalidManifest".GetLocalized());
            if (!entry.IsStub)
                state.Originals[entry.RemoteName] = new OriginalEntry
                {
                    RemoteName = entry.RemoteName,
                    Line = entry.Line,
                    Md5 = entry.Md5,
                    Hash = entry.Hash,
                    FileSize = entry.FileSize
                };
        }

        string desiredResText;
        try
        {
            int matched = PatchManifestText(resSourceText, new HashSet<string>(allTargets.Keys, StringComparer.OrdinalIgnoreCase), out desiredResText);
            if (matched != allTargets.Count)
                throw new InvalidDataException("Cutscene_AlignmentInvalidManifest".GetLocalized());
        }
        catch (JsonException)
        {
            throw new InvalidDataException("Cutscene_AlignmentInvalidManifest".GetLocalized());
        }

        string desiredDataText = ReadPromotedManifest(P("data_versions_remote"), P("data_versions_persist"));
        string desiredSilenceText = ReadPromotedManifest(P("silence_data_versions_remote"), P("silence_data_versions_persist"));
        ValidatePlainManifest(desiredDataText);
        ValidatePlainManifest(desiredSilenceText);

        ValidateAllManifestTargets(desiredResText, allTargets.Keys, token);
        var desiredRevisions = BuildDesiredRevisions(persistentRoot);
        string? streamingMetadataDir = Path.Combine(Path.GetDirectoryName(persistentRoot) ?? gameDir, "StreamingAssets");
        string streamingBaseHashPath = Path.Combine(streamingMetadataDir, "res_versions_streaming");
        string? desiredBaseHash = File.Exists(streamingBaseHashPath)
            ? await HashUtility.Md5FileAsync(streamingBaseHashPath, token).ConfigureAwait(false)
            : null;

        var managed = GetManagedFiles(persistentRoot);
        var backup = CreateBackup(workRoot, gameDir, persistentRoot, managed, stateBefore, removals, allTargets.Keys, token);
        string liveStatePath = Path.Combine(workRoot, "state.json");
        var warnings = new List<string>();
        long reclaimed = 0;
        try
        {
            // Pre-plan names now so an interrupted process can recover from backup-info.json.
            foreach (var target in allTargets.Values)
            {
                foreach (string original in new[] { target.StreamingPath, target.PersistentPath })
                {
                    FileInfo info = new(original);
                    if (info.Exists && info.Length > 0 && (info.Attributes & FileAttributes.ReparsePoint) == 0)
                        backup.Info.StagedOriginals.Add(new StagedOriginalInfo
                        {
                            OriginalPath = info.FullName,
                            StagedPath = info.FullName + StagingInfix + backup.Info.CreatedAt + "-" + Guid.NewGuid().ToString("N")[..8]
                        });
                }
                // Persistent 占位覆盖全部目标（包括此前只有 Streaming 零占位的条目）。
                // 仅记录事务前不存在或非零的文件：它们由本次事务新建，回滚时可安全移除。
                FileInfo persistentBefore = new(target.PersistentPath);
                if (!persistentBefore.Exists || persistentBefore.Length != 0)
                    backup.Info.CreatedStubs.Add(Path.GetFullPath(target.PersistentPath));
            }
            WriteBackupInfo(backup);

            foreach (var moved in backup.Info.StagedOriginals)
            {
                token.ThrowIfCancellationRequested();
                var current = new FileInfo(moved.OriginalPath);
                if (!current.Exists || (current.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                    throw new InvalidOperationException("Cutscene_RescanRequired".GetLocalized());
                if ((current.Attributes & FileAttributes.ReadOnly) != 0)
                    current.Attributes &= ~FileAttributes.ReadOnly;
                // Clearing ReadOnly invalidates FileInfo's cached metadata. Capture the size
                // before moving the source, otherwise Length would query the now-missing path.
                long originalLength = current.Length;
                File.Move(moved.OriginalPath, moved.StagedPath);
                reclaimed += originalLength;
            }

            foreach (var target in allTargets.Values)
            {
                token.ThrowIfCancellationRequested();
                EnsureTargetNoReparse(target.PersistentPath);
                EnsureExistingParentsNoReparse(target.PersistentPath, gameDir);
                Directory.CreateDirectory(Path.GetDirectoryName(target.PersistentPath)!);
                // 旧版 NTFS 锁会拒绝写打开：仅在文件确为本次目标的零字节占位时先解除旧锁。
                if (File.Exists(target.PersistentPath) && new FileInfo(target.PersistentPath).Length == 0
                    && CutsceneProtectionService.IsStubbedAndLocked(target.PersistentPath))
                    CutsceneProtectionService.UnlockFile(target.PersistentPath, deleteFile: false);
                using (FileStream created = new(target.PersistentPath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None))
                {
                    if (created.Length != 0)
                        throw new InvalidOperationException("Cutscene_RescanRequired".GetLocalized());
                }
            }
            // Zero-byte files from the old NTFS-lock implementation are migrated in place;
            // remove any remaining deny-write ACL so the placeholder behaves like an ordinary file.
            foreach (var target in allTargets.Values)
            {
                token.ThrowIfCancellationRequested();
                foreach (string path in new[] { target.StreamingPath, target.PersistentPath })
                {
                    if (File.Exists(path) && new FileInfo(path).Length == 0
                        && CutsceneProtectionService.IsStubbedAndLocked(path))
                        CutsceneProtectionService.UnlockFile(path, deleteFile: false);
                }
                if (File.Exists(target.StreamingPath) && new FileInfo(target.StreamingPath).Length != 0)
                    throw new InvalidOperationException("Cutscene_RescanRequired".GetLocalized());
                if (!File.Exists(target.PersistentPath) || new FileInfo(target.PersistentPath).Length != 0)
                    throw new InvalidOperationException("Cutscene_RescanRequired".GetLocalized());
            }

            WriteAtomicText(P("res_versions_persist"), desiredResText, token);
            WriteAtomicText(P("data_versions_persist"), desiredDataText, token);
            WriteAtomicText(P("silence_data_versions_persist"), desiredSilenceText, token);
            if (!string.IsNullOrEmpty(desiredBaseHash))
                WriteAtomicText(P("base_res_version_hash"), desiredBaseHash, token);
            foreach (var (name, value) in desiredRevisions)
                WriteAtomicText(P(name), value, token);

            // Only after all new contents are written do we retire the remote/base/cache metadata.
            foreach (string name in SourceManifestNames.Concat(["base_revision"]))
                DeleteManagedFile(P(name));
            foreach (string cache in Directory.EnumerateFiles(persistentRoot, "cache_versions_*", SearchOption.TopDirectoryOnly).ToArray())
                DeleteManagedFile(cache);

            SelfCheck(P, desiredResText, desiredDataText, desiredSilenceText, desiredBaseHash, desiredRevisions, allTargets.Keys);
            SaveState(liveStatePath, state);
            backup.Info.State = "Committed";
            WriteBackupInfo(backup);
        }
        catch
        {
            RollbackPreparedBackup(backup, liveStatePath, stateBefore);
            throw;
        }

        // Commit point passed. Original media kept under hidden sibling names can now be reclaimed.
        foreach (var moved in backup.Info.StagedOriginals)
        {
            try
            {
                FileInfo staged = new(moved.StagedPath);
                if (staged.Exists)
                {
                    if ((staged.Attributes & FileAttributes.ReadOnly) != 0)
                        staged.Attributes &= ~FileAttributes.ReadOnly;
                    File.Delete(moved.StagedPath);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                warnings.Add(moved.StagedPath);
                DebugLog.Warn(nameof(CutsceneManifestAlignmentService), $"无法回收暂存资源 {moved.StagedPath}: {ex.Message}");
            }
        }

        return new CutsceneAlignmentResult(explicitTargets.Count, reclaimed, backup.DirectoryPath, warnings);
    }

    internal static async Task<int> RestoreLatestBackupAsync(CutsceneCatalog catalog, CancellationToken token)
    {
        string gameDir = Path.GetFullPath(catalog.GameDirectory);
        string persistentRoot = Path.GetFullPath(catalog.PersistentRootDirectory);
        string workRoot = GetWorkDirectory(gameDir, catalog.Scheme.IsOversea);
        if (!Directory.Exists(workRoot))
            throw new InvalidOperationException("Cutscene_AlignmentRestoreUnavailable".GetLocalized());
        ValidateDirectoryChain(persistentRoot, gameDir);
        ValidateDirectoryChain(workRoot, AppPaths.DataDir);
        RecoverInterruptedTransactions(workRoot, gameDir, persistentRoot);
        await Task.Yield();

        BackupHandle? latest = null;
        foreach (string dir in Directory.EnumerateDirectories(workRoot, "backup-*").OrderByDescending(Path.GetFileName))
        {
            string infoPath = Path.Combine(dir, "backup-info.json");
            if (!File.Exists(infoPath))
                continue;
            BackupInfo? info = JsonSerializer.Deserialize<BackupInfo>(File.ReadAllText(infoPath, Encoding.UTF8), JsonOptions);
            if (info is null || !info.State.Equals("Committed", StringComparison.OrdinalIgnoreCase)
                || !PathsEqual(info.GameDirectory, gameDir) || !PathsEqual(info.PersistentDirectory, persistentRoot))
                continue;
            latest = new BackupHandle { DirectoryPath = dir, MetadataPath = Path.Combine(dir, "PersistentMeta"), Info = info };
            break;
        }
        if (latest is null || !Directory.Exists(latest.MetadataPath))
            throw new InvalidOperationException("Cutscene_AlignmentRestoreUnavailable".GetLocalized());

        token.ThrowIfCancellationRequested();
        // 先完整校验备份；任何缺失或不安全的文件名都在改动当前清单前拒绝。
        var restoreNames = latest.Info.ManagedFiles
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (restoreNames.Length == 0)
            throw new InvalidDataException("Cutscene_AlignmentInvalidManifest".GetLocalized());
        foreach (string name in restoreNames)
        {
            if (!IsManagedMetadataName(name) || !File.Exists(Path.Combine(latest.MetadataPath, name)))
                throw new InvalidDataException("Cutscene_AlignmentInvalidManifest".GetLocalized());
        }
        string resName = restoreNames.FirstOrDefault(name => name.Equals("res_versions_persist", StringComparison.OrdinalIgnoreCase))
            ?? restoreNames.FirstOrDefault(name => name.Equals("res_versions_remote", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException("Cutscene_AlignmentInvalidManifest".GetLocalized());
        try
        {
            ParseManifest(File.ReadAllText(Path.Combine(latest.MetadataPath, resName), Encoding.UTF8));
        }
        catch (JsonException)
        {
            throw new InvalidDataException("Cutscene_AlignmentInvalidManifest".GetLocalized());
        }

        // 为当前状态保存内部回滚副本；不写入 backup-info.json，因此不会成为“上次清理”的候选。
        var currentManaged = GetManagedFiles(persistentRoot);
        string rollbackDir = Path.Combine(workRoot, "restore-rollback-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(rollbackDir);
        foreach (string file in currentManaged)
            File.Copy(file, Path.Combine(rollbackDir, Path.GetFileName(file)), overwrite: false);
        string stateBeforePath = Path.Combine(latest.DirectoryPath, "state-before.json");
        string liveStatePath = Path.Combine(workRoot, "state.json");
        if (File.Exists(liveStatePath))
            File.Copy(liveStatePath, Path.Combine(rollbackDir, "state.json"), overwrite: false);

        try
        {
            foreach (string name in restoreNames)
            {
                token.ThrowIfCancellationRequested();
                CopyAtomic(Path.Combine(latest.MetadataPath, name), Path.Combine(persistentRoot, name), token);
            }
            foreach (string file in currentManaged)
            {
                token.ThrowIfCancellationRequested();
                string name = Path.GetFileName(file);
                if (!restoreNames.Contains(name, StringComparer.OrdinalIgnoreCase) && File.Exists(file))
                {
                    CutsceneProtectionService.UnlockFile(file);
                    DeleteManagedFile(file);
                }
            }
            if (File.Exists(stateBeforePath))
                CopyAtomic(stateBeforePath, liveStatePath, token);
            else if (File.Exists(liveStatePath))
                File.Delete(liveStatePath);

            foreach (string stub in latest.Info.CreatedStubs)
            {
                if (string.IsNullOrWhiteSpace(stub) || !IsSafePersistentMediaPath(stub, persistentRoot))
                    continue;
                try
                {
                    FileInfo file = new(stub);
                    if (file.Exists && file.Length == 0
                        && (file.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) == 0)
                    {
                        CutsceneProtectionService.UnlockFile(stub);
                        file.Delete();
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    DebugLog.Warn(nameof(CutsceneManifestAlignmentService), $"还原时未删除占位文件 {stub}: {ex.Message}");
                }
            }
        }
        catch
        {
            // 回滚到还原前的元数据，媒体文件不受影响。
            foreach (string name in restoreNames)
            {
                string saved = Path.Combine(rollbackDir, name);
                string target = Path.Combine(persistentRoot, name);
                try
                {
                    if (File.Exists(saved)) CopyAtomic(saved, target, CancellationToken.None);
                    else if (File.Exists(target) && !currentManaged.Contains(target, StringComparer.OrdinalIgnoreCase))
                    {
                        CutsceneProtectionService.UnlockFile(target);
                        DeleteManagedFile(target);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    DebugLog.Warn(nameof(CutsceneManifestAlignmentService), "还原回滚失败: " + ex.Message);
                }
            }
            foreach (string file in Directory.EnumerateFiles(rollbackDir))
            {
                string name = Path.GetFileName(file);
                if (name.Equals("state.json", StringComparison.OrdinalIgnoreCase))
                {
                    try { CopyAtomic(file, liveStatePath, CancellationToken.None); }
                    catch (IOException) { }
                    continue;
                }
                try
                {
                    string target = Path.Combine(persistentRoot, name);
                    if (!restoreNames.Contains(name, StringComparer.OrdinalIgnoreCase) && File.Exists(file))
                        CopyAtomic(file, target, CancellationToken.None);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            throw;
        }
        finally
        {
            try { Directory.Delete(rollbackDir, recursive: true); }
            catch (IOException) { }
        }
        return latest.Info.TargetRemoteNames.Count;
    }

    /// <summary>下载并合并真实资源之后，把对应资源从空占位条目恢复为原始条目。</summary>
    internal static async Task<int> RestoreEntriesAsync(
        CutsceneCatalog catalog, IReadOnlyList<CutsceneAlignmentRestoreItem> items, CancellationToken token)
    {
        if (items.Count == 0)
            return 0;
        string gameDir = Path.GetFullPath(catalog.GameDirectory);
        string persistentRoot = Path.GetFullPath(catalog.PersistentRootDirectory);
        string workRoot = GetWorkDirectory(gameDir, catalog.Scheme.IsOversea);
        ValidateDirectoryChain(persistentRoot, gameDir);
        string persistPath = Path.Combine(persistentRoot, "res_versions_persist");
        if (!File.Exists(persistPath))
            throw new InvalidOperationException("Cutscene_AlignmentRestoreEntryUnavailable".GetLocalized());
        string text = File.ReadAllText(persistPath, Encoding.UTF8);
        ManifestParseResult parsed;
        try { parsed = ParseManifest(text); }
        catch (JsonException) { throw new InvalidDataException("Cutscene_AlignmentInvalidManifest".GetLocalized()); }

        AlignmentState state = LoadState(workRoot, gameDir);
        var replacements = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var lineReplacements = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in items.DistinctBy(i => i.RemoteName, StringComparer.OrdinalIgnoreCase))
        {
            if (!parsed.Entries.TryGetValue(item.RemoteName, out ManifestEntry? entry) || !entry.IsStub)
                continue;
            if (!state.Originals.TryGetValue(entry.RemoteName, out OriginalEntry? original)
                || string.IsNullOrWhiteSpace(original.Line)
                || !original.Md5.Equals(item.ExpectedMd5, StringComparison.OrdinalIgnoreCase)
                || original.FileSize <= 0)
                throw new InvalidOperationException("Cutscene_AlignmentRestoreEntryUnavailable".GetLocalized());
            ManifestParseResult restored;
            try { restored = ParseManifest(original.Line + "\n"); }
            catch (JsonException) { throw new InvalidOperationException("Cutscene_AlignmentRestoreEntryUnavailable".GetLocalized()); }
            if (!restored.Entries.TryGetValue(entry.RemoteName, out ManifestEntry? originalEntry)
                || originalEntry.IsStub
                || !originalEntry.Md5.Equals(item.ExpectedMd5, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Cutscene_AlignmentRestoreEntryUnavailable".GetLocalized());
            replacements[entry.RemoteName] = originalEntry.Line;
            lineReplacements[entry.Line] = originalEntry.Line;
        }
        if (replacements.Count == 0)
            return 0;

        token.ThrowIfCancellationRequested();
        // Rewrite only the entries whose real downloaded copy was just verified.
        var sb = new StringBuilder(text.Length + replacements.Count * 48);
        int pos = 0;
        while (pos < text.Length)
        {
            int newline = text.IndexOf('\n', pos);
            int end = newline < 0 ? text.Length : newline;
            int lineEnd = end;
            bool cr = lineEnd > pos && text[lineEnd - 1] == '\r';
            if (cr) lineEnd--;
            string line = text[pos..lineEnd];
            if (!string.IsNullOrWhiteSpace(line) && lineReplacements.TryGetValue(line, out string? originalLine))
                sb.Append(originalLine);
            else
                sb.Append(line);
            if (cr) sb.Append('\r');
            if (newline >= 0) sb.Append('\n');
            pos = newline < 0 ? text.Length : newline + 1;
        }
        var stateBefore = CloneState(state);
        try
        {
            WriteAtomicText(persistPath, sb.ToString(), token);
            foreach (string name in replacements.Keys)
                state.Originals.Remove(name);
            SaveState(Path.Combine(workRoot, "state.json"), state);
        }
        catch
        {
            // Keep the previous manifest in memory; no restore journal directory is
            // needed when both files are replaced atomically. A stale state entry is
            // harmless and is ignored once the manifest entry is no longer a stub.
            try { WriteAtomicText(persistPath, text, CancellationToken.None); }
            catch (Exception ex) { DebugLog.Warn(nameof(CutsceneManifestAlignmentService), "Unable to restore manifest after failed update: " + ex.Message); }
            try { SaveState(Path.Combine(workRoot, "state.json"), stateBefore); }
            catch (Exception ex) { DebugLog.Warn(nameof(CutsceneManifestAlignmentService), "Unable to restore alignment state: " + ex.Message); }
            throw;
        }
        return replacements.Count;
    }

    /// <summary>
    /// 自愈“媒体已提交、清单尚未补写时进程中断”的状态。仅处理同时满足
    /// 真实文件尺寸已完整、清单仍为占位、历史原始条目和当前资源 MD5 一致的目标。
    /// </summary>
    internal static async Task ReconcileRestoredMediaAsync(CutsceneCatalog catalog, CancellationToken token)
    {
        string gameDir = Path.GetFullPath(catalog.GameDirectory);
        string persistentRoot = Path.GetFullPath(catalog.PersistentRootDirectory);
        string workRoot = GetWorkDirectory(gameDir, catalog.Scheme.IsOversea);
        string persistPath = Path.Combine(persistentRoot, "res_versions_persist");
        if (!Directory.Exists(workRoot) || !File.Exists(persistPath))
            return;
        IDisposable lease;
        try
        {
            // A catalog scan must not race an active conversion or edit metadata while
            // the game has files open. Reconciliation is best-effort and retried later.
            lease = await GameServerOperation.EnterAsync(gameDir, token).ConfigureAwait(false);
        }
        catch (InvalidOperationException) when (!token.IsCancellationRequested)
        {
            return;
        }
        using (lease)
            await ReconcileRestoredMediaUnderLeaseAsync(catalog, gameDir, persistentRoot, workRoot, persistPath, token)
                .ConfigureAwait(false);
    }

    private static async Task ReconcileRestoredMediaUnderLeaseAsync(CutsceneCatalog catalog, string gameDir,
        string persistentRoot, string workRoot, string persistPath, CancellationToken token)
    {
        AlignmentState state = LoadState(workRoot, gameDir);
        if (state.Originals.Count == 0)
            return;
        ManifestParseResult parsed;
        try
        {
            parsed = ParseManifest(await File.ReadAllTextAsync(persistPath, Encoding.UTF8, token).ConfigureAwait(false));
        }
        catch (JsonException)
        {
            return;
        }

        var items = new Dictionary<string, CutsceneAlignmentRestoreItem>(StringComparer.OrdinalIgnoreCase);
        var installedPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void AddIfInterrupted(string remoteName, string assetMd5, bool installed, string installedPath)
        {
            if (!installed || !parsed.Entries.TryGetValue(remoteName, out ManifestEntry? entry) || !entry.IsStub
                || !state.Originals.TryGetValue(remoteName, out OriginalEntry? original)
                || string.IsNullOrWhiteSpace(original.Line) || original.FileSize <= 0
                || !original.Md5.Equals(assetMd5, StringComparison.OrdinalIgnoreCase))
                return;
            if (items.TryAdd(remoteName, new CutsceneAlignmentRestoreItem(remoteName, assetMd5)))
                installedPaths[remoteName] = installedPath;
        }
        foreach (CutsceneAsset video in catalog.Videos)
        {
            string path = video.PersistentBytes == video.Asset.AssetSize
                ? Path.Combine(catalog.PersistentVideoDirectory, video.Name)
                : Path.Combine(catalog.VideoDirectory, video.Name);
            AddIfInterrupted($"StandaloneWindows64/{video.Name}", video.Asset.AssetHashMd5, video.IsInstalled, path);
        }
        foreach (CutsceneAudioAsset audio in catalog.Audios)
        {
            string rel = audio.RelativePath.Replace('/', Path.DirectorySeparatorChar);
            string path = audio.PersistentBytes == audio.Asset.AssetSize
                ? Path.Combine(catalog.PersistentAudioDirectory, rel)
                : Path.Combine(catalog.AudioDirectory, rel);
            AddIfInterrupted(audio.RelativePath, audio.Asset.AssetHashMd5, audio.IsInstalled, path);
        }
        var verified = new List<CutsceneAlignmentRestoreItem>();
        foreach (var item in items.Values)
        {
            try
            {
                if (string.Equals(await HashUtility.Md5FileAsync(installedPaths[item.RemoteName], token).ConfigureAwait(false),
                        item.ExpectedMd5, StringComparison.OrdinalIgnoreCase))
                    verified.Add(item);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                DebugLog.Info(nameof(CutsceneManifestAlignmentService), "Deferred reconciliation: media is not readable yet");
            }
        }
        if (verified.Count > 0)
            await RestoreEntriesAsync(catalog, verified, token).ConfigureAwait(false);
    }

    private static BackupHandle CreateBackup(
        string workRoot, string gameDir, string persistentRoot, string[] managed,
        AlignmentState stateBefore, IReadOnlyList<CutsceneAlignmentTarget> removals,
        IEnumerable<string> targets, CancellationToken token)
    {
        string createdAt = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + "-" + Guid.NewGuid().ToString("N")[..6];
        string finalDir = Path.Combine(workRoot, "backup-" + createdAt);
        string tempDir = finalDir + ".tmp";
        string metaDir = Path.Combine(tempDir, "PersistentMeta");
        Directory.CreateDirectory(metaDir);
        try
        {
            foreach (string file in managed)
            {
                token.ThrowIfCancellationRequested();
                File.Copy(file, Path.Combine(metaDir, Path.GetFileName(file)), overwrite: false);
            }
            string tempInfo = Path.Combine(tempDir, "backup-info.json");
            File.WriteAllText(tempInfo, JsonSerializer.Serialize(new BackupInfo
            {
                State = "Prepared", GameDirectory = gameDir, PersistentDirectory = persistentRoot,
                CreatedAt = createdAt, ManagedFiles = managed.Select(file => Path.GetFileName(file)!).ToList(),
                TargetRemoteNames = targets.ToList()
            }, JsonOptions), Utf8NoBom);
            File.WriteAllText(Path.Combine(tempDir, "state-before.json"), JsonSerializer.Serialize(stateBefore, JsonOptions), Utf8NoBom);
            Directory.Move(tempDir, finalDir);
            BackupInfo info = JsonSerializer.Deserialize<BackupInfo>(File.ReadAllText(Path.Combine(finalDir, "backup-info.json"), Encoding.UTF8), JsonOptions)!;
            return new BackupHandle { DirectoryPath = finalDir, MetadataPath = Path.Combine(finalDir, "PersistentMeta"), Info = info };
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    private static void WriteBackupInfo(BackupHandle backup) =>
        WriteAtomicText(Path.Combine(backup.DirectoryPath, "backup-info.json"), JsonSerializer.Serialize(backup.Info, JsonOptions), CancellationToken.None);

    private static void RollbackPreparedBackup(BackupHandle backup, string liveStatePath, AlignmentState stateBefore)
    {
        var errors = new List<string>();
        // 始终优先信任备份目录中的事务前状态，避免中断恢复或调用方传入空对象丢失历史条目。
        stateBefore = LoadStateBefore(backup.DirectoryPath, backup.Info.GameDirectory);
        try
        {
            foreach (var moved in backup.Info.StagedOriginals)
            {
                try
                {
                    if (!IsSafeBackupPath(moved.OriginalPath, backup.Info.GameDirectory, backup.Info.PersistentDirectory)
                        || !IsSafeBackupPath(moved.StagedPath, backup.Info.GameDirectory, backup.Info.PersistentDirectory)
                        || !Path.GetFileName(moved.StagedPath).StartsWith(Path.GetFileName(moved.OriginalPath) + StagingInfix, StringComparison.Ordinal))
                        throw new IOException("Cutscene_UnsafePath".GetLocalized());
                    if (!File.Exists(moved.StagedPath))
                        continue;
                    FileInfo original = new(moved.OriginalPath);
                    if (original.Exists)
                    {
                        if (original.Length != 0) throw new IOException("暂存资源还原前原路径不是零字节占位。");
                        File.Delete(moved.OriginalPath);
                    }
                    File.Move(moved.StagedPath, moved.OriginalPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    errors.Add(ex.Message);
                }
            }
            foreach (string created in backup.Info.CreatedStubs)
            {
                try
                {
                    if (!IsSafeBackupPath(created, backup.Info.GameDirectory, backup.Info.PersistentDirectory))
                        continue;
                    FileInfo info = new(created);
                    if (info.Exists && info.Length == 0 && (info.Attributes & FileAttributes.ReparsePoint) == 0)
                        File.Delete(created);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    errors.Add(ex.Message);
                }
            }
            foreach (string name in backup.Info.ManagedFiles.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!IsManagedMetadataName(name))
                    continue;
                string source = Path.Combine(backup.MetadataPath, name);
                try
                {
                    string target = Path.Combine(backup.Info.PersistentDirectory, name);
                    if (!File.Exists(source))
                    {
                        if (File.Exists(target)) DeleteManagedFile(target);
                        continue;
                    }
                    CopyAtomic(source, target, CancellationToken.None);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    errors.Add(ex.Message);
                }
            }
            // Remove metadata files first created by this transaction. They were absent from the snapshot.
            foreach (string name in PersistentFixedFiles)
            {
                if (backup.Info.ManagedFiles.Contains(name, StringComparer.OrdinalIgnoreCase))
                    continue;
                try
                {
                    string target = Path.Combine(backup.Info.PersistentDirectory, name);
                    if (IsManagedMetadataName(name) && File.Exists(target))
                        DeleteManagedFile(target);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    errors.Add(ex.Message);
                }
            }
            try
            {
                string stateBeforePath = Path.Combine(backup.DirectoryPath, "state-before.json");
                if (stateBefore.Originals.Count == 0)
                {
                    if (File.Exists(liveStatePath))
                        File.Delete(liveStatePath);
                }
                else if (File.Exists(stateBeforePath))
                    File.Copy(stateBeforePath, liveStatePath, overwrite: true);
                else
                    SaveState(liveStatePath, stateBefore);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errors.Add(ex.Message);
            }
            backup.Info.State = "RolledBack";
            backup.Info.Warnings = errors;
            WriteBackupInfo(backup);
        }
        catch (Exception ex)
        {
            DebugLog.Warn(nameof(CutsceneManifestAlignmentService), "回滚记录写入失败: " + ex.Message);
            errors.Add(ex.Message);
        }
        if (errors.Count > 0)
            DebugLog.Warn(nameof(CutsceneManifestAlignmentService), "回滚过程中部分操作失败: " + string.Join("; ", errors));
    }

    private static void RecoverInterruptedTransactions(string workRoot, string gameDir, string persistentRoot)
    {
        foreach (string dir in Directory.EnumerateDirectories(workRoot, "backup-*"))
        {
            if (dir.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) continue;
            string infoPath = Path.Combine(dir, "backup-info.json");
            if (!File.Exists(infoPath)) continue;
            BackupInfo? info;
            try { info = JsonSerializer.Deserialize<BackupInfo>(File.ReadAllText(infoPath, Encoding.UTF8), JsonOptions); }
            catch (JsonException) { continue; }
            if (info is null || !PathsEqual(info.GameDirectory, gameDir) || !PathsEqual(info.PersistentDirectory, persistentRoot))
                continue;
            string metaDir = Path.Combine(dir, "PersistentMeta");
            if (info.State.Equals("Prepared", StringComparison.OrdinalIgnoreCase) && Directory.Exists(metaDir))
            {
                var backup = new BackupHandle { DirectoryPath = dir, MetadataPath = metaDir, Info = info };
                RollbackPreparedBackup(backup, Path.Combine(workRoot, "state.json"),
                    LoadStateBefore(dir, gameDir));
            }
            else if (info.State.Equals("Committed", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var moved in info.StagedOriginals)
                {
                    try
                    {
                        if (IsSafeBackupPath(moved.StagedPath, gameDir, persistentRoot)
                            && Path.GetFileName(moved.StagedPath).StartsWith(Path.GetFileName(moved.OriginalPath) + StagingInfix, StringComparison.Ordinal))
                        {
                            FileInfo staged = new(moved.StagedPath);
                            if (staged.Exists && (staged.Attributes & FileAttributes.ReparsePoint) == 0)
                            {
                                if ((staged.Attributes & FileAttributes.ReadOnly) != 0)
                                    staged.Attributes &= ~FileAttributes.ReadOnly;
                                File.Delete(moved.StagedPath);
                            }
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        DebugLog.Warn(nameof(CutsceneManifestAlignmentService), "无法清理上次暂存资源: " + ex.Message);
                    }
                }
            }
        }
    }

    private static AlignmentState LoadStateBefore(string backupDirectory, string gameDir)
    {
        string path = Path.Combine(backupDirectory, "state-before.json");
        try
        {
            if (File.Exists(path))
            {
                AlignmentState? loaded = JsonSerializer.Deserialize<AlignmentState>(
                    File.ReadAllText(path, Encoding.UTF8), JsonOptions);
                if (loaded is not null)
                {
                    loaded.Originals ??= new(StringComparer.OrdinalIgnoreCase);
                    if (string.IsNullOrWhiteSpace(loaded.GameDirectory))
                        loaded.GameDirectory = gameDir;
                    return loaded;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
        }
        return new AlignmentState { GameDirectory = gameDir };
    }

    private static void ValidateTargets(CutsceneCatalog catalog, IReadOnlyList<CutsceneAlignmentTarget> removals, IReadOnlyList<CutsceneAlignmentTarget> placeholders)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var target in removals.Concat(placeholders))
        {
            if (!seen.Add(target.RemoteName))
                throw new InvalidOperationException("Cutscene_RescanRequired".GetLocalized());
            ValidateRemoteName(target.RemoteName);
            string s = Path.GetFullPath(target.StreamingPath);
            string p = Path.GetFullPath(target.PersistentPath);
            bool isVideo = IsUnder(catalog.VideoDirectory, s) && IsUnder(catalog.PersistentVideoDirectory, p);
            bool isAudio = IsUnder(catalog.AudioDirectory, s) && IsUnder(catalog.PersistentAudioDirectory, p);
            string relativeS = isVideo ? Path.GetRelativePath(catalog.VideoDirectory, s)
                : isAudio ? Path.GetRelativePath(catalog.AudioDirectory, s) : string.Empty;
            string relativeP = isVideo ? Path.GetRelativePath(catalog.PersistentVideoDirectory, p)
                : isAudio ? Path.GetRelativePath(catalog.PersistentAudioDirectory, p) : string.Empty;
            string expectedRemote = isVideo ? "StandaloneWindows64/" + relativeS.Replace('\\', '/')
                : isAudio ? relativeS.Replace('\\', '/') : string.Empty;
            bool valid = (isVideo || isAudio)
                && relativeS.Equals(relativeP, StringComparison.OrdinalIgnoreCase)
                && target.RemoteName.Equals(expectedRemote, StringComparison.OrdinalIgnoreCase)
                && target.StreamingPath.Equals(s, StringComparison.OrdinalIgnoreCase)
                && target.PersistentPath.Equals(p, StringComparison.OrdinalIgnoreCase);
            if (!valid)
                throw new IOException("Cutscene_UnsafePath".GetLocalized());
            EnsureTargetNoReparse(s);
            EnsureTargetNoReparse(p);
            EnsureExistingParentsNoReparse(s, catalog.GameDirectory);
            EnsureExistingParentsNoReparse(p, catalog.GameDirectory);
        }
    }

    private static void ValidateRemoteName(string remoteName)
    {
        if (string.IsNullOrWhiteSpace(remoteName) || remoteName.Contains('\\') || remoteName.StartsWith('/')
            || Path.IsPathRooted(remoteName))
            throw new IOException("Cutscene_UnsafePath".GetLocalized());
        string[] segments = remoteName.Split('/');
        if (segments.Length != 2 || segments.Any(part => part.Length == 0 || part is "." or ".."
            || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new IOException("Cutscene_UnsafePath".GetLocalized());
    }

    private static async Task ValidateRemovalAsync(CutsceneAlignmentTarget target, CancellationToken token)
    {
        bool foundIntact = false;
        foreach (var (path, expected) in new[] { (target.StreamingPath, target.ExpectedLocalBytes), (target.PersistentPath, target.ExpectedPersistentBytes) })
        {
            token.ThrowIfCancellationRequested();
            FileInfo info = new(path);
            if (!info.Exists)
            {
                if (expected != 0) throw new InvalidOperationException("Cutscene_RescanRequired".GetLocalized());
                continue;
            }
            if ((info.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                throw new IOException("Cutscene_UnsafePath".GetLocalized());
            if (info.Length != expected)
                throw new InvalidOperationException("Cutscene_RescanRequired".GetLocalized());
            if (info.Length == 0) continue;
            if (info.Length != target.AssetSize || string.IsNullOrWhiteSpace(target.AssetHashMd5))
                throw new InvalidOperationException("Cutscene_RescanRequired".GetLocalized());
            string md5 = await HashUtility.Md5FileAsync(path, token).ConfigureAwait(false);
            if (!md5.Equals(target.AssetHashMd5, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Cutscene_RescanRequired".GetLocalized());
            foundIntact = true;
        }
        if (!foundIntact)
            throw new InvalidOperationException("Cutscene_RescanRequired".GetLocalized());
    }

    private static string ReadPromotedManifest(string remotePath, string persistPath)
    {
        string source = File.Exists(remotePath) ? remotePath : persistPath;
        if (!File.Exists(source))
            throw new InvalidDataException("Cutscene_AlignmentInvalidManifest".GetLocalized());
        return File.ReadAllText(source, Encoding.UTF8);
    }

    private static void ValidatePlainManifest(string text)
    {
        try { _ = ParseManifest(text); }
        catch (JsonException) { throw new InvalidDataException("Cutscene_AlignmentInvalidManifest".GetLocalized()); }
    }

    private static Dictionary<string, string> BuildDesiredRevisions(string persistentRoot)
    {
        long maxRes = 0;
        long maxAudio = 0;
        foreach (string name in new[] { "res_revision", "res_revision_eternal" })
        {
            string path = Path.Combine(persistentRoot, name);
            if (File.Exists(path) && long.TryParse(File.ReadAllText(path).Trim(), out long value) && value > 0)
                maxRes = Math.Max(maxRes, value);
        }
        foreach (string name in new[] { "audio_revision", "PatchDone" })
        {
            string path = Path.Combine(persistentRoot, name);
            if (File.Exists(path) && long.TryParse(File.ReadAllText(path).Trim(), out long value) && value > 0)
                maxAudio = Math.Max(maxAudio, value);
        }
        foreach (string cache in Directory.EnumerateFiles(persistentRoot, "cache_versions_*", SearchOption.TopDirectoryOnly))
        {
            if (long.TryParse(Path.GetFileName(cache)["cache_versions_".Length..], out long value) && value > 0)
                maxRes = Math.Max(maxRes, value);
        }
        if (maxRes <= 0)
            throw new InvalidDataException("Cutscene_AlignmentInvalidManifest".GetLocalized());
        if (maxAudio <= 0)
            maxAudio = maxRes;
        return RevisionTargets.ToDictionary(name => name,
            name => (name.Equals("audio_revision", StringComparison.OrdinalIgnoreCase)
                || name.Equals("PatchDone", StringComparison.OrdinalIgnoreCase) ? maxAudio : maxRes).ToString(),
            StringComparer.OrdinalIgnoreCase);
    }

    private static string[] GetManagedFiles(string persistentRoot) =>
        Directory.EnumerateFiles(persistentRoot, "*", SearchOption.TopDirectoryOnly)
            .Where(path => PersistentFixedFiles.Contains(Path.GetFileName(path))
                || Path.GetFileName(path).StartsWith("cache_versions_", StringComparison.OrdinalIgnoreCase))
            .ToArray();

    private static void ValidateAllManifestTargets(string text, IEnumerable<string> names, CancellationToken token)
    {
        foreach (string name in names)
        {
            token.ThrowIfCancellationRequested();
        }
        ManifestParseResult parsed;
        try { parsed = ParseManifest(text); }
        catch (JsonException) { throw new InvalidDataException("Cutscene_AlignmentInvalidManifest".GetLocalized()); }
        foreach (string name in names)
        {
            if (!parsed.Entries.TryGetValue(name, out ManifestEntry? entry) || !entry.IsStub)
                throw new InvalidDataException("Cutscene_AlignmentInvalidManifest".GetLocalized());
        }
    }

    private static ManifestParseResult ParseManifest(string text)
    {
        var entries = new Dictionary<string, ManifestEntry>(StringComparer.OrdinalIgnoreCase);
        var lines = new List<string>();
        int pos = 0;
        while (pos < text.Length)
        {
            int nl = text.IndexOf('\n', pos);
            int end = nl < 0 ? text.Length : nl;
            int lineEnd = end > pos && text[end - 1] == '\r' ? end - 1 : end;
            string line = text[pos..lineEnd];
            lines.Add(line);
            if (!string.IsNullOrWhiteSpace(line))
            {
                using JsonDocument document = JsonDocument.Parse(line);
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                    throw new JsonException("Manifest line must be an object.");
                var props = new HashSet<string>(StringComparer.Ordinal);
                foreach (JsonProperty property in document.RootElement.EnumerateObject())
                {
                    if (!props.Add(property.Name))
                        throw new JsonException("Duplicate manifest property: " + property.Name);
                }
                JsonElement root = document.RootElement;
                if (!root.TryGetProperty("remoteName", out JsonElement remoteElement)
                    || remoteElement.ValueKind != JsonValueKind.String
                    || !root.TryGetProperty("md5", out JsonElement md5Element)
                    || md5Element.ValueKind != JsonValueKind.String
                    || !root.TryGetProperty("hash", out JsonElement hashElement)
                    || hashElement.ValueKind != JsonValueKind.String
                    || !root.TryGetProperty("fileSize", out JsonElement sizeElement)
                    || !sizeElement.TryGetInt64(out long fileSize) || fileSize < 0)
                    throw new JsonException("Manifest entry fields are invalid.");
                string remote = remoteElement.GetString()!;
                if (!entries.TryAdd(remote, new ManifestEntry
                {
                    RemoteName = remote,
                    Md5 = md5Element.GetString()!,
                    Hash = hashElement.GetString()!,
                    FileSize = fileSize,
                    Line = line,
                    Json = JsonNode.Parse(line)?.AsObject()
                }))
                    throw new JsonException("Duplicate remoteName: " + remote);
            }
            pos = nl < 0 ? text.Length : nl + 1;
        }
        return new ManifestParseResult(entries, lines);
    }

    private static int PatchManifestText(string text, HashSet<string> remoteNames, out string result)
    {
        // Parse first so malformed or duplicate-key manifests never reach string manipulation.
        ManifestParseResult parsed = ParseManifest(text);
        foreach (string remoteName in remoteNames)
        {
            if (!parsed.Entries.ContainsKey(remoteName))
                throw new JsonException("Target not found: " + remoteName);
        }
        var sb = new StringBuilder(text.Length + remoteNames.Count * 8);
        int matched = 0;
        int pos = 0;
        while (pos < text.Length)
        {
            int nl = text.IndexOf('\n', pos);
            int end = nl < 0 ? text.Length : nl;
            int lineEnd = end > pos && text[end - 1] == '\r' ? end - 1 : end;
            string line = text[pos..lineEnd];
            bool cr = lineEnd != end;
            if (!string.IsNullOrWhiteSpace(line))
            {
                ManifestEntry entry = ParseManifest(line + "\n").Entries.Values.First();
                if (remoteNames.Contains(entry.RemoteName))
                {
                    matched++;
                    if (entry.IsStub)
                    {
                        sb.Append(line);
                    }
                    else
                    {
                        JsonObject obj = entry.Json!;
                        obj["md5"] = EmptyMd5;
                        obj["hash"] = EmptyHash;
                        obj["fileSize"] = 0;
                        sb.Append(obj.ToJsonString());
                    }
                }
                else
                {
                    // Unselected entries stay byte-for-byte identical (including unknown fields).
                    sb.Append(line);
                }
            }
            if (cr) sb.Append('\r');
            if (nl >= 0) sb.Append('\n');
            pos = nl < 0 ? text.Length : nl + 1;
        }
        result = sb.ToString();
        return matched;
    }

    private static void SelfCheck(
        Func<string, string> path, string res, string data, string silence, string? baseHash,
        IReadOnlyDictionary<string, string> revisions, IEnumerable<string> targets)
    {
        if (!string.Equals(File.ReadAllText(path("res_versions_persist"), Encoding.UTF8), res, StringComparison.Ordinal)
            || !string.Equals(File.ReadAllText(path("data_versions_persist"), Encoding.UTF8), data, StringComparison.Ordinal)
            || !string.Equals(File.ReadAllText(path("silence_data_versions_persist"), Encoding.UTF8), silence, StringComparison.Ordinal))
            throw new IOException("Cutscene_AlignmentInvalidManifest".GetLocalized());
        if (!string.IsNullOrEmpty(baseHash)
            && !string.Equals(File.ReadAllText(path("base_res_version_hash"), Encoding.UTF8).Trim(), baseHash, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Cutscene_AlignmentInvalidManifest".GetLocalized());
        foreach (var (name, value) in revisions)
        {
            if (!string.Equals(File.ReadAllText(path(name), Encoding.UTF8).Trim(), value, StringComparison.Ordinal))
                throw new IOException("Cutscene_AlignmentInvalidManifest".GetLocalized());
        }
        ValidateAllManifestTargets(res, targets, CancellationToken.None);
        foreach (string name in SourceManifestNames.Concat(["base_revision"]))
        {
            if (File.Exists(path(name)))
                throw new IOException("Cutscene_AlignmentInvalidManifest".GetLocalized());
        }
    }

    private static AlignmentState LoadState(string workRoot, string gameDir)
    {
        string path = Path.Combine(workRoot, "state.json");
        if (!File.Exists(path))
            return new AlignmentState { GameDirectory = gameDir };
        try
        {
            AlignmentState state = JsonSerializer.Deserialize<AlignmentState>(File.ReadAllText(path, Encoding.UTF8), JsonOptions)
                ?? new AlignmentState { GameDirectory = gameDir };
            state.GameDirectory = gameDir;
            state.Originals ??= new(StringComparer.OrdinalIgnoreCase);
            return state;
        }
        catch (JsonException)
        {
            throw new InvalidDataException("Cutscene_AlignmentInvalidManifest".GetLocalized());
        }
    }

    private static AlignmentState CloneState(AlignmentState source) => new()
    {
        Schema = source.Schema,
        GameDirectory = source.GameDirectory,
        Originals = new Dictionary<string, OriginalEntry>(source.Originals, StringComparer.OrdinalIgnoreCase)
    };

    private static void SaveState(string path, AlignmentState state) =>
        WriteAtomicText(path, JsonSerializer.Serialize(state, JsonOptions), CancellationToken.None);

    private static void WriteAtomicText(string path, string text, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string temp = path + ".pm-align-" + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.WriteThrough))
            using (var writer = new StreamWriter(stream, Utf8NoBom))
            {
                writer.Write(text);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            if (File.Exists(path))
            {
                FileAttributes attrs = File.GetAttributes(path);
                if ((attrs & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
            }
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    private static void DeleteManagedFile(string path)
    {
        if (!File.Exists(path)) return;
        FileAttributes attrs = File.GetAttributes(path);
        if ((attrs & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new IOException("Cutscene_UnsafePath".GetLocalized());
        if ((attrs & FileAttributes.ReadOnly) != 0)
            File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
        File.Delete(path);
    }

    private static void EnsureTargetNoReparse(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return;
        FileAttributes attrs = File.GetAttributes(path);
        if ((attrs & FileAttributes.ReparsePoint) != 0 || Directory.Exists(path))
            throw new IOException("Cutscene_UnsafePath".GetLocalized());
    }

    private static void EnsureExistingParentsNoReparse(string filePath, string gameDir)
    {
        string stop = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameDir));
        for (DirectoryInfo? current = new FileInfo(filePath).Directory; current is not null; current = current.Parent)
        {
            if (current.Exists && (current.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Cutscene_UnsafePath".GetLocalized());
            if (string.Equals(Path.TrimEndingDirectorySeparator(current.FullName), stop, StringComparison.OrdinalIgnoreCase))
                return;
        }
        throw new IOException("Cutscene_UnsafePath".GetLocalized());
    }

    private static void ValidateDirectoryChain(string directory, string stopAt)
    {
        string stop = Path.GetFullPath(stopAt);
        bool reachedStop = false;
        for (DirectoryInfo? current = new(Path.GetFullPath(directory)); current is not null; current = current.Parent)
        {
            if (!current.Exists || (current.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Cutscene_UnsafePath".GetLocalized());
            if (PathsEqual(current.FullName, stop))
            {
                reachedStop = true;
                break;
            }
        }
        if (!reachedStop)
            throw new IOException("Cutscene_UnsafePath".GetLocalized());
    }

    private static bool IsManagedMetadataName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Contains('\\') || name.Contains('/')
            || name is "." or ".." || Path.IsPathRooted(name))
            return false;
        return PersistentFixedFiles.Contains(name)
            || name.StartsWith("cache_versions_", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSafeStreamingMediaPath(string path, string persistentRoot)
    {
        string dataDir = Path.GetDirectoryName(persistentRoot) ?? string.Empty;
        return IsUnder(Path.Combine(dataDir, "StreamingAssets", "VideoAssets"), path)
            || IsUnder(Path.Combine(dataDir, "StreamingAssets", "AudioAssets"), path);
    }

    private static bool IsSafePersistentMediaPath(string path, string persistentRoot)
    {
        return IsUnder(Path.Combine(persistentRoot, "VideoAssets"), path)
            || IsUnder(Path.Combine(persistentRoot, "AudioAssets"), path);
    }

    private static bool IsSafeBackupPath(string path, string gameDir, string persistentRoot)
    {
        string full = Path.GetFullPath(path);
        return IsSafeStreamingMediaPath(full, persistentRoot) || IsSafePersistentMediaPath(full, persistentRoot);
    }

    private static void CopyAtomic(string source, string target, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        byte[] bytes = File.ReadAllBytes(source);
        string temp = target + ".pm-align-" + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            if (File.Exists(target))
            {
                FileAttributes attrs = File.GetAttributes(target);
                if ((attrs & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                    throw new IOException("Cutscene_UnsafePath".GetLocalized());
                if ((attrs & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(target, attrs & ~FileAttributes.ReadOnly);
            }
            File.Move(temp, target, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    private static bool IsUnder(string root, string path)
    {
        string fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string fullPath = Path.GetFullPath(path);
        string relative = Path.GetRelativePath(fullRoot, fullPath);
        return relative != "." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            && relative != ".." && !Path.IsPathRooted(relative);
    }

    private static bool PathsEqual(string? left, string right) =>
        !string.IsNullOrWhiteSpace(left)
        && string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)), StringComparison.OrdinalIgnoreCase);

}
