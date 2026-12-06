namespace MedIO.Mllp.Client;

/// <summary>Exponential backoff with jitter for client retries.</summary>
internal static class RetryBackoff
{
    /// <summary>
    /// The delay before retry number <paramref name="retry"/> (1 for the first retry): the base delay doubled per retry and capped
    /// at <paramref name="maxDelay"/>, then scaled into its upper half by <paramref name="randomUnit"/> (0 to 1) so clients do not retry in step.
    /// </summary>
    public static TimeSpan Compute(int retry, TimeSpan baseDelay, TimeSpan maxDelay, double randomUnit)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(retry, 1);
        var ceiling = baseDelay.TotalMilliseconds * Math.Pow(2, Math.Min(retry - 1, 30));
        ceiling = Math.Min(ceiling, maxDelay.TotalMilliseconds);
        return TimeSpan.FromMilliseconds(ceiling * (0.5 + (0.5 * randomUnit)));
    }
}
