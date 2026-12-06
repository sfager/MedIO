using System.Net.Sockets;
using MedIO.Mllp.Net;

namespace MedIO.Mllp.Tests.Client;

[TestFixture]
public class SocketTuningTests
{
    [Test]
    public void Apply_NewSocket_EnablesKeepAliveAndNoDelay()
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);

        SocketTuning.Apply(socket);

        Assert.Multiple(() =>
        {
            Assert.That(socket.NoDelay, Is.True);
            Assert.That(Convert.ToInt32(socket.GetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive), System.Globalization.CultureInfo.InvariantCulture), Is.Not.Zero);
        });
    }

    [Test]
    public void Apply_NewSocket_KeepAliveStartsBelowFourMinutes()
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);

        SocketTuning.Apply(socket);

        var seconds = Convert.ToInt32(socket.GetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime), System.Globalization.CultureInfo.InvariantCulture);
        Assert.That(seconds, Is.InRange(1, 240));
    }
}
