using System.Text.Json;

namespace InfiniteDesktopComposer.Windows.Tests;

/// <summary>Test-only discovery for an explicit, bounded activation of an exact owned HWND.</summary>
internal static class OwnedInputActivationHandoff
{
    public static bool TryWait(string? directory, OwnedInputActivationRequest request,
        Func<bool> isOwnedWindow, Func<bool> isOwnedForeground, CancellationToken cancellationToken,
        TimeSpan? timeout = null)
    {
        if (string.IsNullOrWhiteSpace(directory)) return false;
        if (!Path.IsPathFullyQualified(directory) || !Directory.Exists(directory))
            throw new InvalidOperationException("IDC_INPUT_ACTIVATION_DIRECTORY must name an existing absolute owned artifacts directory.");
        if (!isOwnedWindow()) return false;

        var duration = timeout ?? TimeSpan.FromSeconds(60);
        if (duration < TimeSpan.Zero || duration > TimeSpan.FromSeconds(60))
            throw new ArgumentOutOfRangeException(nameof(timeout));
        var path = Path.Combine(directory, $"owned-input-{request.Token:N}.ready.json");
        var pendingPath = path + ".pending";
        var createdPending = false;
        var published = false;
        try
        {
            using (var stream = new FileStream(pendingPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                createdPending = true;
                JsonSerializer.Serialize(stream, new
                {
                    request.ProcessId, request.ProcessStartTimeUtc, request.WindowHandle,
                    request.WindowClass, request.WindowTitle, request.Token,
                    ExpiresAtUtc = DateTime.UtcNow + duration
                });
            }
            File.Move(pendingPath, path); // Publish complete JSON; never replace another run's request.
            published = true;
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!isOwnedWindow()) return false;
                if (elapsed.Elapsed >= duration) return false;
                if (isOwnedForeground()) return true;
                cancellationToken.WaitHandle.WaitOne(TimeSpan.FromMilliseconds(25));
            }
        }
        finally
        {
            if (published) File.Delete(path);
            else if (createdPending) File.Delete(pendingPath);
        }
    }
}

internal sealed record OwnedInputActivationRequest(int ProcessId, DateTime ProcessStartTimeUtc,
    string WindowHandle, string WindowClass, string WindowTitle, Guid Token);
