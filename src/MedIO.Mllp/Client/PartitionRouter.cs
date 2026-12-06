using System.Text;

namespace MedIO.Mllp.Client;

/// <summary>Maps a partition key to one of a feed's connections, so a key's messages always share a connection and keep their order.</summary>
internal static class PartitionRouter
{
    /// <summary>Picks a connection index. A message without a key goes to connection 0.</summary>
    public static int Select(string? key, int connections)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(connections);
        if (connections == 1 || string.IsNullOrEmpty(key))
        {
            return 0;
        }

        // FNV-1a: stable across processes and runs, unlike string.GetHashCode.
        var hash = 2166136261u;
        foreach (var b in Encoding.UTF8.GetBytes(key))
        {
            hash = (hash ^ b) * 16777619u;
        }

        return (int)(hash % (uint)connections);
    }
}
