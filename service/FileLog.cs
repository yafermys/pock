using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text;

namespace PhoneControl;

/// <summary>
/// Plain text log files: %ProgramData%\PhoneControl\logs\pock-yyyyMMdd.log, one per day,
/// kept for 14 days. Writing happens on a background thread so logging never blocks.
/// </summary>
public sealed class FileLogProvider : ILoggerProvider
{
    private const int KeepDays = 14;
    private readonly string _dir;
    private readonly BlockingCollection<string> _queue = new(4096);
    private readonly Thread _writer;

    public FileLogProvider(string dataDir)
    {
        _dir = Path.Combine(dataDir, "logs");
        Directory.CreateDirectory(_dir);
        _writer = new Thread(WriteLoop) { IsBackground = true, Name = "pock-log" };
        _writer.Start();
        Prune();
    }

    public static string LogDir(string dataDir) => Path.Combine(dataDir, "logs");

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, Short(categoryName));

    private static string Short(string category) =>
        category.StartsWith("PhoneControl.", StringComparison.Ordinal) ? category["PhoneControl.".Length..] : category;

    internal void Write(string line) => _queue.TryAdd(line);

    private void WriteLoop()
    {
        foreach (string line in _queue.GetConsumingEnumerable())
        {
            try
            {
                var sb = new StringBuilder(line).Append('\n');
                // Drain whatever else is waiting in one write.
                while (sb.Length < 64 * 1024 && _queue.TryTake(out string? more)) sb.Append(more).Append('\n');
                File.AppendAllText(Path.Combine(_dir, $"pock-{DateTime.Now:yyyyMMdd}.log"), sb.ToString(), Encoding.UTF8);
            }
            catch (Exception) { /* disk full / locked: drop the line */ }
        }
    }

    private void Prune()
    {
        try
        {
            foreach (var f in new DirectoryInfo(_dir).GetFiles("pock-*.log"))
                if (f.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-KeepDays)) f.Delete();
        }
        catch (Exception) { }
    }

    public void Dispose()
    {
        _queue.CompleteAdding();
        _writer.Join(TimeSpan.FromSeconds(2));
    }

    private sealed class FileLogger(FileLogProvider owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) =>
            logLevel >= (category.StartsWith("Microsoft", StringComparison.Ordinal) ? LogLevel.Warning : LogLevel.Information);

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                                Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            string level = logLevel switch
            {
                LogLevel.Trace => "TRC", LogLevel.Debug => "DBG", LogLevel.Information => "INF",
                LogLevel.Warning => "WRN", LogLevel.Error => "ERR", _ => "CRT",
            };
            string text = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level} [{category}] {formatter(state, exception)}";
            if (exception is not null) text += Environment.NewLine + exception;
            owner.Write(text);
        }
    }
}

/// <summary>Builds the zip that "Create diagnostics report" saves.</summary>
public static class Diagnostics
{
    public static byte[] BuildZip(string dataDir, RulesStore store, string extraInfo)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var info = new StringBuilder()
                .AppendLine($"Pock {Updater.CurrentVersion}")
                .AppendLine($"Created: {DateTimeOffset.Now:O}")
                .AppendLine($"Trusted clock: {Clock.UtcNow:O} (system skew {Clock.SystemSkew})")
                .AppendLine($"Time zone: {Clock.Zone.Id} / Windows: {TimeZoneInfo.Local.Id}")
                .AppendLine($"OS: {Environment.OSVersion} {(Environment.Is64BitOperatingSystem ? "x64" : "x86")}")
                .AppendLine($"Machine: {Environment.MachineName}")
                .AppendLine($"Console user: {store.ActiveUser}")
                .AppendLine(extraInfo);
            Add(zip, "info.txt", info.ToString());

            // Settings without password hashes.
            lock (store.Sync)
            {
                var s = store.Settings;
                Add(zip, "settings.txt", string.Join(Environment.NewLine,
                    $"language={s.Language}", $"theme={s.Theme}", $"lockMode={s.LockMode}",
                    $"requireApprovalAtLogon={s.RequireApprovalAtLogon}",
                    $"requireApprovalAfterRemoteShutdown={s.RequireApprovalAfterRemoteShutdown}",
                    $"lockWindowsToo={s.LockWindowsToo}", $"allowRemoteUnlock={s.AllowRemoteUnlock}",
                    $"hasParentPin={s.ParentPin is not null}", $"hasGatePassword={s.GatePassword is not null}",
                    $"hasRecoveryCode={s.RecoveryCode is not null}", $"updateFeed={s.UpdateFeedUrl}",
                    $"groups={store.Rules.Groups.Count}", $"sites={store.Rules.Sites.Count}", $"users={store.Rules.Users.Count}"));
            }

            foreach (string name in new[] { "gate.json", "clock.json", "activity.json" })
            {
                string path = Path.Combine(dataDir, name);
                if (File.Exists(path)) AddFile(zip, name, path, 512 * 1024);
            }
            string logs = FileLogProvider.LogDir(dataDir);
            if (Directory.Exists(logs))
                foreach (var f in new DirectoryInfo(logs).GetFiles("pock-*.log").OrderByDescending(f => f.Name).Take(3))
                    AddFile(zip, "logs/" + f.Name, f.FullName, 2 * 1024 * 1024);
        }
        return ms.ToArray();
    }

    private static void Add(ZipArchive zip, string name, string text)
    {
        using var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
        w.Write(text);
    }

    /// <summary>Copies a file (shared read, it may be open for writing); keeps only the last <paramref name="maxBytes"/>.</summary>
    private static void AddFile(ZipArchive zip, string name, string path, long maxBytes)
    {
        try
        {
            using var src = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (src.Length > maxBytes) src.Seek(-maxBytes, SeekOrigin.End);
            using var dst = zip.CreateEntry(name).Open();
            src.CopyTo(dst);
        }
        catch (Exception) { }
    }
}
