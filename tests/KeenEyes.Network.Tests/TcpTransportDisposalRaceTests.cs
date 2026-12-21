#pragma warning disable xUnit1051 // Use TestContext.Current.CancellationToken

using System.Net;
using System.Net.Sockets;
using System.Reflection;
using KeenEyes.Network.Transport;
using KeenEyes.Network.Transport.Tcp;

namespace KeenEyes.Network.Tests;

/// <summary>
/// Regression tests for the race between a background receive-loop disconnect
/// (which disposes the connection stream) and a game-loop send.
/// </summary>
[Collection("NetworkTests")]
public class TcpTransportDisposalRaceTests
{
    private static object? GetPrivateField(object target, string name)
    {
        var field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        return field.GetValue(target);
    }

    private static object? GetIndexerValue(object target, int key)
    {
        var indexer = target.GetType().GetProperty("Item", BindingFlags.Instance | BindingFlags.Public);
        Assert.NotNull(indexer);
        return indexer.GetValue(target, [key]);
    }

    [Fact]
    public async Task SendToAll_WhenConnectionStreamIsDisposedDuringSend_DoesNotThrow()
    {
        using var server = new TcpTransport();
        using var client = new TcpTransport();

        await server.ListenAsync(0);
        var port = server.LocalPort;

        int? connectedClientId = null;
        int? disconnectedClientId = null;
        server.ClientConnected += id => connectedClientId = id;
        server.ClientDisconnected += id => disconnectedClientId = id;

        await client.ConnectAsync("127.0.0.1", port);
        await Task.Delay(100);
        server.Update();

        Assert.NotNull(connectedClientId);

        // Simulate the receive-loop disconnect winning the race after the
        // game loop already resolved this connection: the stream is disposed
        // while the connection entry is still present for Send/SendToAll.
        var connections = GetPrivateField(server, "connections");
        Assert.NotNull(connections);
        var connection = GetIndexerValue(connections, connectedClientId.Value);
        Assert.NotNull(connection);

        // Swap in a disposed stream on the live connection entry so the race
        // outcome is deterministic without stopping the receive loop first.
        using var dummyListener = new TcpListener(IPAddress.Loopback, 0);
        dummyListener.Start();
        using var dummyClient = new TcpClient();
        dummyClient.Connect(IPAddress.Loopback, ((IPEndPoint)dummyListener.LocalEndpoint).Port);
        using var acceptedDummy = dummyListener.AcceptTcpClient();
        var disposedStream = dummyClient.GetStream();
        disposedStream.Dispose();
        var streamField = connection.GetType().GetField("<Stream>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(streamField);
        streamField.SetValue(connection, disposedStream);

        var exception = Record.Exception(() => server.SendToAll(new byte[] { 1, 2, 3 }, DeliveryMode.ReliableOrdered));

        Assert.Null(exception);
        Assert.Equal(connectedClientId, disconnectedClientId);
    }
}
