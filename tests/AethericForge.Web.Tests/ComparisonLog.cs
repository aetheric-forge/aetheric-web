using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;

namespace AethericForge.Web.Tests;

internal sealed class ComparisonLog : ILoggerProvider, ILogger
{
    public ConcurrentQueue<string> Messages { get; } = new();
    public ILogger CreateLogger(string categoryName) => this;
    public void Dispose() { }
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel level) => true;
    public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        var message = formatter(state, exception);
        if (message.Contains("comparison LegacyAllowed=")) Messages.Enqueue(message);
    }
}
