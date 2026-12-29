/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

using System.Buffers;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using PaiMengLauncher.Models.App;

namespace PaiMengLauncher.Services;

/// <summary>
/// Network client for the public GitHub Releases API and asset download.
/// It does not discover update sources from any other service.
/// </summary>
public sealed class GithubReleaseClient
{
    private const int BufferSize = 128 * 1024;
    private readonly HttpClient _apiClient;
    private readonly HttpClient _downloadClient;
    private readonly Uri _latestReleaseUri;
    private readonly string _userAgent;

    public GithubReleaseClient(HttpClient apiClient, HttpClient downloadClient, string userAgent,
        Uri? latestReleaseUri = null)
    {
        _apiClient = apiClient ?? throw new ArgumentNullException(nameof(apiClient));
        _downloadClient = downloadClient ?? throw new ArgumentNullException(nameof(downloadClient));
        _userAgent = string.IsNullOrWhiteSpace(userAgent) ? "PaiMengLauncher" : userAgent.Trim();
        _latestReleaseUri = latestReleaseUri ?? new Uri(GithubReleaseUpdatePolicy.LatestReleaseApiUrl);
    }

    public async Task<GithubReleaseUpdate> FetchLatestReleaseAsync(CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, _latestReleaseUri);
        request.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");

        using var response = await _apiClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"GitHub release API returned HTTP {(int)response.StatusCode}.", null, response.StatusCode);
        }

        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return GithubReleaseUpdatePolicy.ParseLatestRelease(json);
    }

    public async Task<string> DownloadInstallerAsync(GithubReleaseUpdate update, string destinationDirectory,
        IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        GithubReleaseUpdatePolicy.ValidateUpdate(update);
        if (string.IsNullOrWhiteSpace(destinationDirectory))
            throw new ArgumentException("A destination directory is required.", nameof(destinationDirectory));

        var directory = Path.GetFullPath(destinationDirectory);
        Directory.CreateDirectory(directory);
        var destination = Path.Combine(directory, update.InstallerName);
        if (File.Exists(destination))
        {
            if (await HasExpectedHashAsync(destination, update, cancellationToken).ConfigureAwait(false))
            {
                progress?.Report(1d);
                return destination;
            }

            File.Delete(destination);
        }

        var temporary = destination + ".part";
        try
        {
            if (File.Exists(temporary))
                File.Delete(temporary);

            using var request = new HttpRequestMessage(HttpMethod.Get, update.DownloadUrl);
            request.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
            using var response = await _downloadClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException(
                    $"GitHub installer download returned HTTP {(int)response.StatusCode}.", null,
                    response.StatusCode);
            }

            if (response.Content.Headers.ContentLength is long advertisedLength &&
                advertisedLength != update.InstallerSize)
                throw new InvalidDataException("Downloaded installer length does not match the GitHub release asset.");

            byte[]? buffer = null;
            try
            {
                buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
                await using var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                await using var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long totalBytes = 0;
                var lastPercent = -1;

                while (true)
                {
                    var read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken)
                        .ConfigureAwait(false);
                    if (read == 0)
                        break;

                    totalBytes += read;
                    if (totalBytes > update.InstallerSize || totalBytes > GithubReleaseUpdatePolicy.MaxInstallerBytes)
                        throw new InvalidDataException("Downloaded installer is larger than the GitHub release asset.");

                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    hash.AppendData(buffer, 0, read);

                    var percent = (int)Math.Min(100, totalBytes * 100 / update.InstallerSize);
                    if (percent != lastPercent)
                    {
                        lastPercent = percent;
                        progress?.Report(percent / 100d);
                    }
                }

                await output.FlushAsync(cancellationToken).ConfigureAwait(false);
                if (totalBytes != update.InstallerSize)
                    throw new InvalidDataException("Downloaded installer is shorter than the GitHub release asset.");

                var actualHash = hash.GetHashAndReset();
                var expectedHash = Convert.FromHexString(update.Sha256);
                if (!CryptographicOperations.FixedTimeEquals(actualHash, expectedHash))
                    throw new InvalidDataException("Downloaded installer failed SHA-256 verification.");
            }
            finally
            {
                if (buffer != null)
                    ArrayPool<byte>.Shared.Return(buffer);
            }

            File.Move(temporary, destination, overwrite: true);
            progress?.Report(1d);
            return destination;
        }
        catch
        {
            try
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
            catch
            {
            }

            throw;
        }
    }

    private static async Task<bool> HasExpectedHashAsync(string path, GithubReleaseUpdate update,
        CancellationToken cancellationToken)
    {
        try
        {
            var file = new FileInfo(path);
            if (file.Length != update.InstallerSize)
                return false;

            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
            using var sha256 = SHA256.Create();
            var actual = await sha256.ComputeHashAsync(stream, cancellationToken).ConfigureAwait(false);
            var expected = Convert.FromHexString(update.Sha256);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
