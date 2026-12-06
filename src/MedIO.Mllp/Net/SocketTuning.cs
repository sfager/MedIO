using System.Net.Sockets;

namespace MedIO.Mllp.Net;

/// <summary>Socket options shared by the server and client.</summary>
internal static class SocketTuning
{
    // Keepalive probes start well below the 4-minute default idle timeout of Azure load balancers,
    // so idle connections are not dropped silently (docs/design.md, Client design and Deployment targets).
    private const int KeepAliveTimeSeconds = 60;
    private const int KeepAliveIntervalSeconds = 10;
    private const int KeepAliveRetryCount = 3;

    public static void Apply(Socket socket)
    {
        socket.NoDelay = true;
        socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
        try
        {
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, KeepAliveTimeSeconds);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, KeepAliveIntervalSeconds);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, KeepAliveRetryCount);
        }
        catch (Exception ex) when (ex is SocketException or PlatformNotSupportedException)
        {
            // Plain keepalive is on; the OS defaults for the timings apply.
        }
    }
}
