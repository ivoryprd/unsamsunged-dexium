using System.Collections.Concurrent;
using System.Diagnostics;
using Windows.Storage;

namespace Dexium.Diagnostics;

public enum LogLevel { Debug, Info, Warning, Error }

public readonly record struct LogEntry(DateTimeOffset Time, LogLevel Level, string Area, string Message)
{
    public override string ToString() => $"{Time:HH:mm:ss.fff} {Level,-7} [{Area}] {Message}";
}

/// <summary>
/// Small in-memory + file logger. The last entries are shown in the app's diagnostics panel
/// and written to %LOCALAPPDATA%\Packages\&lt;app&gt;\LocalState\dexium.log.
/// </summary>
public static class Log
{
    private const int MaxEntries = 500;
    private static readonly ConcurrentQueue<LogEntry> Entries = new();
    private static readonly BlockingCollection<string> FileQueue = new(boundedCapacity: 4096);
    private static int _writerStarted;

    public static event Action<LogEntry>? EntryAdded;

    public static IReadOnlyCollection<LogEntry> Snapshot => Entries.ToArray();

    public static void Debug(string area, string message) => Write(LogLevel.Debug, area, message);
    public static void Info(string area, string message) => Write(LogLevel.Info, area, message);
    public static void Warn(string area, string message) => Write(LogLevel.Warning, area, message);
    public static void Error(string area, string message, Exception? ex = null) =>
        Write(LogLevel.Error, area, ex is null ? message : $"{message}: {ex.GetType().Name}: {ex.Message} (0x{ex.HResult:X8})");

    public static void Write(LogLevel level, string area, string message)
    {
        var entry = new LogEntry(DateTimeOffset.Now, level, area, message);
        Entries.Enqueue(entry);
        while (Entries.Count > MaxEntries && Entries.TryDequeue(out _)) { }
        System.Diagnostics.Debug.WriteLine(entry.ToString());
        EnsureWriter();
        FileQueue.TryAdd(entry.ToString());
        try { EntryAdded?.Invoke(entry); } catch { /* UI listeners must not break logging */ }
    }

    private static void EnsureWriter()
    {
        if (Interlocked.Exchange(ref _writerStarted, 1) == 1) return;
        var thread = new Thread(WriterLoop) { IsBackground = true, Name = "Dexium log writer", Priority = ThreadPriority.BelowNormal };
        thread.Start();
    }

    private static void WriterLoop()
    {
        string path;
        try
        {
            path = Path.Combine(ApplicationData.Current.LocalFolder.Path, "dexium.log");
            var info = new FileInfo(path);
            if (info.Exists && info.Length > 2 * 1024 * 1024)
                File.Move(path, path + ".old", overwrite: true);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Dexium: log file unavailable: {ex.Message}");
            return;
        }

        foreach (var line in FileQueue.GetConsumingEnumerable())
        {
            try { File.AppendAllText(path, line + Environment.NewLine); }
            catch { /* disk full or locked: logging is best effort */ }
        }
    }
}
