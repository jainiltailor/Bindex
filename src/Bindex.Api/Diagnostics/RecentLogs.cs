using System.Collections.Concurrent;
using System.Globalization;

namespace Bindex.Api.Diagnostics;

/// <summary>Keeps the most recent log lines in memory so an administrator can include them in a diagnostics bundle.</summary>
public sealed class RecentLogs
{
    public const int Capacity = 2000;
    private readonly ConcurrentQueue<string> _lines = new();

    public void Add(string line)
    {
        _lines.Enqueue(line);
        while (_lines.Count > Capacity && _lines.TryDequeue(out _))
        {
        }
    }

    public IReadOnlyList<string> Snapshot() => [.. _lines];
}

/// <summary>Logger provider that writes Information and above into <see cref="RecentLogs"/>.</summary>
public sealed class RecentLogsProvider(RecentLogs logs, TimeProvider time) : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new Logger(categoryName, logs, time);

    public void Dispose()
    {
    }

    private sealed class Logger(string category, RecentLogs logs, TimeProvider time) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            ArgumentNullException.ThrowIfNull(formatter);
            var line = string.Create(CultureInfo.InvariantCulture,
                $"{time.GetUtcNow():yyyy-MM-ddTHH:mm:ss.fffZ} {logLevel,-11} {category}: {formatter(state, exception)}");
            if (exception is not null)
            {
                line += $" | {exception.GetType().Name}: {exception.Message}";
            }

            logs.Add(line);
        }
    }
}
