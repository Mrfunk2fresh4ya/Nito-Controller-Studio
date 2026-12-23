using System.Collections.Concurrent;
using System.Globalization;

namespace SteelplayBridge;

/// <summary>
/// Small persistent log of runtime events (controller drops, slow ticks, faults) for diagnosing in-game hiccups.
/// Logging never blocks the caller: lines are queued and written by a background task. The file is capped at 1 MB.
/// </summary>
public static class BridgeEventLog
{
    private const long MaxBytes = 1024 * 1024;
    private static readonly ConcurrentQueue<string> Pending = new();
    private static readonly SemaphoreSlim Signal = new(0);
    private static int started;

    public static string Path { get; set; } = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NitoControllerStudio", "Public", "events.log");

    public static void Write(string message)
    {
        Pending.Enqueue(string.Create(CultureInfo.InvariantCulture, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {message}"));
        if (Interlocked.Exchange(ref started, 1) == 0) _ = Task.Run(WriterAsync);
        Signal.Release();
    }

    private static async Task WriterAsync()
    {
        while (true)
        {
            await Signal.WaitAsync().ConfigureAwait(false);
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
                if (File.Exists(Path) && new FileInfo(Path).Length > MaxBytes)
                    File.Move(Path, Path + ".old", overwrite: true);
                using var writer = new StreamWriter(Path, append: true);
                while (Pending.TryDequeue(out var line)) await writer.WriteLineAsync(line).ConfigureAwait(false);
            }
            catch (IOException) { } // diagnostics must never affect play
            catch (UnauthorizedAccessException) { }
        }
    }
}
