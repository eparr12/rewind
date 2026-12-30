using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace Rewind.Core.Tests;

/// <summary>Records every entry every logger writes, at every level, instead of writing it anywhere.</summary>
internal sealed class ListLoggerProvider : ILoggerProvider
{
    private readonly List<(string Category, LogLevel Level, string Message, Exception? Exception)> _entries = [];
    private readonly Channel<string> _messages = Channel.CreateUnbounded<string>();

    public IReadOnlyList<(string Category, LogLevel Level, string Message, Exception? Exception)> Entries
    {
        get
        {
            lock (_entries)
            {
                return [.. _entries];
            }
        }
    }

    /// <summary>
    /// Waits until a logger writes this message, past the last one waited for: how a test knows that a background
    /// service has come that far.
    /// </summary>
    public async Task WaitForAsync(string message, CancellationToken cancellationToken)
    {
        while (await _messages.Reader.ReadAsync(cancellationToken) != message)
        {
        }
    }

    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

    public void Dispose()
    {
    }

    private void Add(string category, LogLevel level, string message, Exception? exception)
    {
        lock (_entries)
        {
            _entries.Add((category, level, message, exception));
        }

        _messages.Writer.TryWrite(message);
    }

    private sealed class Logger(ListLoggerProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            provider.Add(category, logLevel, formatter(state, exception), exception);
    }
}
