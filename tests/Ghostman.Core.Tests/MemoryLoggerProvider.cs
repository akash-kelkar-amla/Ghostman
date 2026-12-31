using Microsoft.Extensions.Logging;

namespace Ghostman.Tests;

/// <summary>Keeps every log line, for tests that check what the server writes to its log.</summary>
sealed class MemoryLoggerProvider : ILoggerProvider
{
    readonly List<(LogLevel Level, string Message, Exception? Exception)> logs = new();

    public IReadOnlyList<(LogLevel Level, string Message, Exception? Exception)> Snapshot(LogLevel? level = null)
    {
        lock (logs)
            return level is null ? logs.ToList() : logs.Where(l => l.Level == level).ToList();
    }

    public ILogger CreateLogger(string categoryName) => new MemoryLogger(this);
    public void Dispose() { }

    sealed class MemoryLogger(MemoryLoggerProvider provider) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var msg = formatter(state, exception);
            lock (provider.logs) provider.logs.Add((logLevel, msg, exception));
        }
    }
}
