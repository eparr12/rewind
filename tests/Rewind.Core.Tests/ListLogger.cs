using Microsoft.Extensions.Logging;

namespace Rewind.Core.Tests;

/// <summary>
/// Records each entry it's asked to log instead of writing it anywhere. A test that needs something done partway
/// through a call, such as a cancel just after one of its steps is logged, can have it done here.
/// </summary>
/// <param name="afterEach">What to do as soon as an entry is recorded, given its level.</param>
internal sealed class ListLogger<T>(Action<LogLevel>? afterEach = null) : ILogger<T>
{
    private readonly List<(LogLevel Level, string Message, Exception? Exception)> _entries = [];

    public IReadOnlyList<(LogLevel Level, string Message, Exception? Exception)> Entries => _entries;

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        _entries.Add((logLevel, formatter(state, exception), exception));
        afterEach?.Invoke(logLevel);
    }
}
