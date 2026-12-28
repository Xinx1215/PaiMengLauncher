/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

namespace PaiMengLauncher.Services;

public sealed record PluginAuditEntry(
    string FolderName,
    string FileName,
    string FullPath,
    string? ConfigFilePath,
    bool IsEnabled);

/// <summary>
/// Plugin inventory telemetry is not part of this offline build. The API is retained
/// only so existing callers compile; it does not inspect files, persist a report state,
/// resolve device identifiers, or create any network request.
/// </summary>
public sealed class PluginAuditReporter
{
    public Task ScanAsync(IReadOnlyList<PluginAuditEntry> plugins, CancellationToken cancellationToken = default)
        => Task.CompletedTask;
}
