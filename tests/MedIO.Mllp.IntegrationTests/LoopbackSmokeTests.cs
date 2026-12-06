using System.Net;
using System.Net.Sockets;

namespace MedIO.Mllp.IntegrationTests;

[TestFixture]
public class LoopbackSmokeTests
{
    [Test]
    public async Task Loopback_ListenOnEphemeralPort_AcceptsAConnection()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        using var client = new TcpClient();
        var accept = listener.AcceptTcpClientAsync();
        await client.ConnectAsync(IPAddress.Loopback, port);
        using var accepted = await accept;

        Assert.That(accepted.Connected, Is.True);
    }
}
