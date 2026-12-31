/*
Copyright (c) PaiMengLauncher Dev Team. All rights reserved.
Licensed under the MIT License.
*/

namespace PaiMengLauncher.Services;

/// <summary>
/// Runs one update check immediately and then once per period without overlap.
/// </summary>
public sealed class PeriodicUpdateCheckRunner
{
    private readonly Func<CancellationToken, Task> _checkAsync;
    private readonly TimeSpan _interval;

    public PeriodicUpdateCheckRunner(Func<CancellationToken, Task> checkAsync, TimeSpan interval)
    {
        _checkAsync = checkAsync ?? throw new ArgumentNullException(nameof(checkAsync));
        if (interval <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(interval));
        _interval = interval;
    }

    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        using var timer = new PeriodicTimer(_interval);
        try
        {
            await _checkAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch
        {
            // A transient network/check failure must not stop future scheduled checks.
        }

        while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
        {
            try
            {
                await _checkAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                // Keep the periodic worker alive for the next tick.
            }
        }
    }
}
