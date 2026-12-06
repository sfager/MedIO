using MedIO.Mllp.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MedIO.Mllp.Diagnostics;

/// <summary>
/// Decides whether redacted debug logging is on. It is off unless <c>RedactedDebug:Enabled</c> is set, and a host
/// that forgets to turn it off loses it anyway: it ends <c>RedactedDebug:Duration</c> after the host started.
/// </summary>
internal sealed partial class MllpDebugGate
{
    private readonly DateTimeOffset _until;
    private readonly bool _enabled;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private int _endLogged;

    public MllpDebugGate(IOptions<MllpOptions> options, ILogger<MllpDebugGate> logger, TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        _logger = logger;
        var debug = options.Value.RedactedDebug;
        _enabled = debug.Enabled;
        _until = _time.GetUtcNow() + debug.Duration;
        if (_enabled)
        {
            Enabled(_logger, _until);
        }
    }

    /// <summary>Whether redacted debug logging is on right now.</summary>
    public bool IsActive
    {
        get
        {
            if (!_enabled)
            {
                return false;
            }

            if (_time.GetUtcNow() < _until)
            {
                return true;
            }

            if (Interlocked.Exchange(ref _endLogged, 1) == 0)
            {
                Ended(_logger);
            }

            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Redacted debug logging is ON until {Until:u}: segment IDs and field counts only, never field values. It switches itself off.")]
    private static partial void Enabled(ILogger logger, DateTimeOffset until);

    [LoggerMessage(Level = LogLevel.Information, Message = "Redacted debug logging has ended; set RedactedDebug:Enabled again to turn it back on.")]
    private static partial void Ended(ILogger logger);
}
