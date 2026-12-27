using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using ChromeCast.Desktop.AudioStreamer.Communication;
using Xunit;

namespace ChromeCast.Desktop.AudioStreamer.Test
{
    /// <summary>
    /// Tests the control connection with a real TLS connection to a device on this computer.
    /// </summary>
    public sealed class DeviceConnectionTests : IDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly X509Certificate2 certificate = CreateCertificate();
        private readonly List<string> receivedByDevice = new();
        private readonly List<string> receivedByApplication = new();
        private readonly List<DeviceState> states = new();
        private readonly ChromeCastMessages messages = new();
        private readonly DeviceConnection connection = new(new FakeLogger());
        private volatile SslStream deviceStream;
        private int connections;
        private int port;

        public DeviceConnectionTests()
        {
            listener.Start();
            port = ((IPEndPoint)listener.LocalEndpoint).Port;
            _ = Task.Run(Accept);
            connection.SetCallback(
                () => "127.0.0.1",
                () => port,
                (state, _) => { lock (states) states.Add(state); },
                message => { lock (receivedByApplication) receivedByApplication.Add(message.PayloadUtf8); },
                action => Task.Run(action));
        }

        [Fact]
        public async Task SendsEveryMessageInOrderFromTheFirstOne()
        {
            for (int i = 1; i <= 50; i++)
                Send(i);

            await Until(() => Received().Count >= 50);
            Assert.Equal(Enumerable.Range(1, 50), Received());
            Assert.Equal(1, connections);
        }

        [Fact]
        public async Task ConnectsAgainWhenTheDeviceClosedTheConnection()
        {
            Send(1);
            await Until(() => Received().Contains(1));
            Assert.True(connection.IsConnected());

            deviceStream.Close();
            await Until(() => !connection.IsConnected());

            Send(2);
            await Until(() => Received().Contains(2));
            Assert.Equal(2, connections);
        }

        [Fact]
        public async Task ReceivesMessagesOnANewConnection()
        {
            Send(1);
            await Until(() => Received().Contains(1));
            deviceStream.Write(Message(10).Take(30).ToArray());
            connection.ReConnect();
            Assert.False(connection.IsConnected());

            Send(2);
            await Until(() => Received().Contains(2));
            deviceStream.Write(Message(11));
            await Until(() => { lock (receivedByApplication) return receivedByApplication.Count > 0; });
            Assert.Contains("\"requestId\":11", Assert.Single(receivedByApplication));
        }

        [Fact]
        public async Task ReportsADeviceThatIsOffAndRecoversWhenItIsBack()
        {
            var devicePort = port;
            var closed = new TcpListener(IPAddress.Loopback, 0);
            closed.Start();
            port = ((IPEndPoint)closed.LocalEndpoint).Port;
            closed.Stop();

            Send(1);
            await Until(() => { lock (states) return states.Contains(DeviceState.ConnectError); });
            Assert.False(connection.IsConnected());

            port = devicePort;
            Send(2);
            await Until(() => Received().Count > 0);
            Assert.Equal(new[] { 2 }, Received());
        }

        private byte[] Message(int requestId) => messages.MessageToByteArray(messages.GetReceiverStatusMessage(requestId));

        private void Send(int requestId) => connection.SendMessage(Message(requestId));

        private List<int> Received()
        {
            lock (receivedByDevice)
                return receivedByDevice.Select(x => int.Parse(x.Split("\"requestId\":")[1].Split(',', '}')[0])).ToList();
        }

        private static async Task Until(Func<bool> condition)
        {
            for (int i = 0; i < 700; i++)
            {
                if (condition())
                    return;
                await Task.Delay(10);
            }
            Assert.Fail("Waited 7 seconds");
        }

        private async Task Accept()
        {
            while (true)
            {
                TcpClient client;
                try { client = await listener.AcceptTcpClientAsync(); }
                catch (Exception) { return; }

                _ = Task.Run(async () =>
                {
                    var stream = new SslStream(client.GetStream());
                    try
                    {
                        await stream.AuthenticateAsServerAsync(certificate);
                        Interlocked.Increment(ref connections);
                        deviceStream = stream;
                        var buffer = new DeviceReceiveBuffer();
                        buffer.SetCallback(message => { lock (receivedByDevice) receivedByDevice.Add(message.PayloadUtf8); });
                        var data = new byte[2048];
                        int count;
                        while ((count = await stream.ReadAsync(data)) > 0)
                            buffer.OnReceive(data[..count]);
                    }
                    catch (Exception) { }
                    client.Close();
                });
            }
        }

        private static X509Certificate2 CreateCertificate()
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=device", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var certificate = request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1));
            return new X509Certificate2(certificate.Export(X509ContentType.Pfx));
        }

        public void Dispose()
        {
            connection.Dispose();
            listener.Stop();
            certificate.Dispose();
        }
    }
}
