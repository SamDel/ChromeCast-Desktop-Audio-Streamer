using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using ChromeCast.Desktop.AudioStreamer.Application.Interfaces;
using ChromeCast.Desktop.AudioStreamer.Communication.Interfaces;
using ChromeCast.Desktop.AudioStreamer.ProtocolBuffer;

namespace ChromeCast.Desktop.AudioStreamer.Communication
{
    public class DeviceConnection : IDeviceConnection, IDisposable
    {
        private Func<string> getHost;
        private Func<int> getPort;
        private Action<DeviceState, string> setDeviceState;
        private Action<CastMessage> onReceiveMessage;
        private Action<Action> startTask;
        private readonly ILogger logger;
        private readonly IDeviceReceiveBuffer deviceReceiveBuffer;
        private const int bufferSize = 2048;
        private TcpClient tcpClient;
        private SslStream sslStream;
        private byte[] receiveBuffer;
        private const int timeoutInMsec = 5000;
        private volatile DeviceConnectionState state;
        private readonly object stateLock = new();
        private readonly Queue<byte[]> sendQueue = new();
        private readonly object sendLock = new();
        private bool IsDisposed = false;

        public DeviceConnection(ILogger loggerIn)
        {
            logger = loggerIn;
            deviceReceiveBuffer = new DeviceReceiveBuffer();
            deviceReceiveBuffer.SetCallback(OnReceiveMessage);
        }

        /// <summary>
        /// Make a connection with the device for the control messages,
        /// start receiving and send the messages that are waiting for the connection.
        /// </summary>
        private void Connect()
        {
            lock (stateLock)
            {
                if (state == DeviceConnectionState.Connecting || state == DeviceConnectionState.Connected)
                    return;

                state = DeviceConnectionState.Connecting;
            }

            try
            {
                Dispose(true);
                IsDisposed = false;
                var host = getHost();
                var port = getPort();

                tcpClient = new TcpClient();
                tcpClient.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
                tcpClient.SendTimeout = timeoutInMsec;
                tcpClient.ReceiveTimeout = timeoutInMsec; // Only used during the handshake, not when waiting for messages.
                if (!tcpClient.ConnectAsync(host, port).Wait(timeoutInMsec))
                    throw new TimeoutException();

                sslStream = new SslStream(tcpClient.GetStream(), false, new RemoteCertificateValidationCallback(DontValidateServerCertificate), null);
                sslStream.AuthenticateAsClient(host, new X509CertificateCollection(), SslProtocols.Tls12, true);
                deviceReceiveBuffer.Clear();
                state = DeviceConnectionState.Connected;
                StartReceive(sslStream);
            }
            catch (Exception ex)
            {
                try
                {
                    CloseConnection();
                    state = DeviceConnectionState.Error;
                    logger.Log($"ex [{getHost?.Invoke()}]: Connect {ex.GetBaseException().Message}");
                    setDeviceState?.Invoke(DeviceState.ConnectError, null);
                }
                catch (Exception innerEx)
                {
                    Console.WriteLine($"Connect:{innerEx.Message}");
                }
                return;
            }

            SendQueuedMessages();
        }

        /// <summary>
        /// Return true if there's a connection with the device.
        /// </summary>
        public bool IsConnected()
        {
            return state.Equals(DeviceConnectionState.Connected);
        }

        /// <summary>
        /// Send a message to a device. 
        /// If the device is not connected, a connection is made first.
        /// </summary>
        /// <param name="send">the message</param>
        public void SendMessage(byte[] send)
        {
            lock (sendQueue)
            {
                sendQueue.Enqueue(send);
            }

            startTask(() => {
                // When a connection is being made the message is sent as soon as there is a connection.
                if (state == DeviceConnectionState.Connected)
                    SendQueuedMessages();
                else
                    Connect();
            });
        }

        /// <summary>
        /// Send the messages, in the order in which they were added.
        /// </summary>
        private void SendQueuedMessages()
        {
            lock (sendLock)
            {
                while (state == DeviceConnectionState.Connected)
                {
                    byte[] message;
                    lock (sendQueue)
                    {
                        if (!sendQueue.TryDequeue(out message))
                            return;
                    }

                    var stream = sslStream;
                    try
                    {
                        stream.Write(message);
                        stream.Flush();
                    }
                    catch (Exception ex)
                    {
                        logger.Log($"ex [{getHost?.Invoke()}]: Send {ex.Message}");
                        OnConnectionLost(stream);
                    }
                }
            }
        }

        /// <summary>
        /// Start receiving messages from the device.
        /// </summary>
        private void StartReceive(SslStream stream)
        {
            if (IsDisposed)
                return;

            try
            {
                receiveBuffer = new byte[bufferSize];
                stream.BeginRead(receiveBuffer, 0, receiveBuffer.Length, DataReceived, stream);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"StartReceive: {ex.Message}");
                OnConnectionLost(stream);
            }
        }

        /// <summary>
        /// The connection is closed by the device, or broken. The next message makes a new connection.
        /// </summary>
        private void OnConnectionLost(SslStream stream)
        {
            lock (stateLock)
            {
                // Ignore a connection that's already replaced or closed.
                if (stream != sslStream || state != DeviceConnectionState.Connected)
                    return;

                CloseConnection();
                state = DeviceConnectionState.Disconnected;
            }
        }

        /// <summary>
        /// Received data from the device.
        /// </summary>
        private void DataReceived(IAsyncResult ar)
        {
            if (ar == null || deviceReceiveBuffer == null || receiveBuffer == null || IsDisposed)
                return;

            SslStream stream = (SslStream)ar.AsyncState;
            if (stream != sslStream)
                return;

            int byteCount;
            try
            {
                byteCount = stream.EndRead(ar);
            }
            catch (Exception ex)
            {
                Console.WriteLine(ex.Message);
                byteCount = 0;
            }

            if (byteCount <= 0)
            {
                OnConnectionLost(stream);
                return;
            }

            deviceReceiveBuffer.OnReceive(receiveBuffer.Take(byteCount).ToArray());
            StartReceive(stream);
        }

        /// <summary>
        /// Callback for the receive buffer, a complete message is received.
        /// </summary>
        /// <param name="castMessage">the message that's received</param>
        private void OnReceiveMessage(CastMessage castMessage)
        {
            if (IsDisposed)
                return;

            onReceiveMessage?.Invoke(castMessage);
        }

        /// <summary>
        /// Dispose the connection. Messages that aren't sent are useless on a next connection.
        /// </summary>
        private void CloseConnection()
        {
            lock (sendQueue)
            {
                sendQueue.Clear();
            }
            Dispose(true);
        }

        /// <summary>
        /// Dispose the connection.
        /// </summary>
        public void Dispose()
        {
            Dispose(true);
        }

        /// <summary>
        /// Dispose.
        /// </summary>
        protected virtual void Dispose(bool cleanupAll)
        {
            IsDisposed = true;
            try
            {
                tcpClient?.Close();
                sslStream?.Close();
                sslStream?.Dispose();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Dispose:{ex.Message}");
            }
        }

        /// <summary>
        /// Don't validate the ssl certificate.
        /// </summary>
        /// <returns></returns>
        public bool DontValidateServerCertificate(object sender, X509Certificate certificate, X509Chain chain, SslPolicyErrors sslPolicyErrors)
        {
            return true;
        }

        /// <summary>
        /// Set callbacks.
        /// </summary>
        public void SetCallback(Func<string> getHostIn, Func<int> getPortIn, Action<DeviceState, string> setDeviceStateIn, Action<CastMessage> onReceiveMessageIn, Action<Action> startTaskIn)
        {
            getHost = getHostIn;
            getPort = getPortIn;
            setDeviceState = setDeviceStateIn;
            onReceiveMessage = onReceiveMessageIn;
            startTask = startTaskIn;
        }
 
        /// <summary>
        /// Close the connection, the next message makes a new connection.
        /// </summary>
        public void ReConnect()
        {
            lock (stateLock)
            {
                if (state == DeviceConnectionState.Connecting)
                    return;

                CloseConnection();
                state = DeviceConnectionState.Disconnected;
            }
        }
    }
}
