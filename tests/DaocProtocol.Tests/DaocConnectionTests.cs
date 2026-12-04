// SPDX-License-Identifier: GPL-3.0-or-later

using DaocProtocol.Net;
using DaocProtocol.Packets;

namespace DaocProtocol.Tests;

/// <summary>The connection's own failure paths, against <see cref="FakeServer"/>.</summary>
public class DaocConnectionTests
{
    private static readonly ServerPacket CryptKey = CaptureFile.Login1127e().ServerPackets()[0];

    [Fact]
    public async Task AnUnexpectedReceiveErrorReachesTheReader()
    {
        // A log sink that throws on a received packet ends the receive loop; the reader must get that
        // error straight away rather than wait for a reply that can no longer arrive.
        await using var server = new FakeServer(_ => [CryptKey]);
        var log = new PacketLog(line =>
        {
            if (line.StartsWith("S→C", StringComparison.Ordinal))
                throw new InvalidOperationException("sink failed");
        });
        await using var connection = new DaocConnection(log);
        await connection.ConnectAsync("127.0.0.1", server.Port);
        await connection.SendAsync(CryptKeyRequest.Code, new byte[7]);

        Task<ServerPacket> receive = connection.ReceiveAsync().AsTask();
        Assert.Same(receive, await Task.WhenAny(receive, Task.Delay(TimeSpan.FromSeconds(5))));
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => receive);
        Assert.Equal("sink failed", e.Message);
    }

    [Fact]
    public async Task DisposingTwiceIsHarmless()
    {
        await using var server = new FakeServer(_ => []);
        var connection = new DaocConnection();
        await connection.ConnectAsync("127.0.0.1", server.Port);
        await connection.DisposeAsync();
        await connection.DisposeAsync();
        await Assert.ThrowsAsync<IOException>(async () => await connection.ReceiveAsync());
    }

    [Fact]
    public async Task AServerCloseIsToldApartFromOurOwnAndStampsWhatArrived()
    {
        // The server's socket closing (a read of 0) is "The server has closed your connection." in the world; our own close
        // isn't. LastReceivedMs moves when bytes arrive (the 15 s silence check).
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        await using var connection = new DaocConnection();
        Task<System.Net.Sockets.TcpClient> accept = listener.AcceptTcpClientAsync();
        await connection.ConnectAsync("127.0.0.1", port);
        long before = connection.LastReceivedMs;
        using (System.Net.Sockets.TcpClient peer = await accept)
        {
            await Task.Delay(50);
            await peer.GetStream().WriteAsync(CryptKey.ToBytes());
            ServerPacket got = await connection.ReceiveAsync();
            Assert.Equal(CryptKey.Code, got.Code);
            Assert.True(connection.LastReceivedMs > before);
            Assert.False(connection.ClosedByServer);
        }
        await Assert.ThrowsAsync<IOException>(async () => await connection.ReceiveAsync());
        Assert.True(connection.ClosedByServer);

        await using var server = new FakeServer(_ => []);
        var ours = new DaocConnection();
        await ours.ConnectAsync("127.0.0.1", server.Port);
        await ours.DisposeAsync();
        Assert.False(ours.ClosedByServer);
    }
}
