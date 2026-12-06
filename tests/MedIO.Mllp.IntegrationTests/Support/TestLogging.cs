using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace MedIO.Mllp.IntegrationTests.Support;

/// <summary>Collects every log line (message plus exception text) so tests can assert on content and on PHI-freedom.</summary>
internal sealed class LogSink
{
    public ConcurrentQueue<(LogLevel Level, string Text)> Entries { get; } = new();

    public IEnumerable<string> Lines => Entries.Select(e => e.Text);
}

internal sealed class SinkLogger<T>(LogSink sink) : ILogger<T>
{
    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        var text = formatter(state, exception);
        if (exception is not null)
        {
            text += " | " + exception;
        }

        sink.Entries.Enqueue((logLevel, text));
    }
}
