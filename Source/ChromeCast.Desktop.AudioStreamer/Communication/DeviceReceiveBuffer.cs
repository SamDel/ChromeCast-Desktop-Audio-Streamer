using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using ChromeCast.Desktop.AudioStreamer.ProtocolBuffer;
using ChromeCast.Desktop.AudioStreamer.Communication.Interfaces;

namespace ChromeCast.Desktop.AudioStreamer.Communication
{
    /// <summary>
    /// Receive buffer used by the socket connection used for control messages.
    /// If a complete message is in the buffer then a call to the callback function is made.
    /// </summary>
    public class DeviceReceiveBuffer : IDeviceReceiveBuffer
    {
        // Control messages are at most 64 KB, a larger size means that the data isn't a control message.
        private const int MaxMessageSize = 1024 * 1024;
        private Action<CastMessage> onReceiveMessage;
        private readonly List<byte> buffer = new();

        /// <summary>
        /// Received data from a device.
        /// </summary>
        /// <param name="data">the received data</param>
        public void OnReceive(byte[] data)
        {
            if (data == null)
                return;

            buffer.AddRange(data);
            ParseMessages();
        }

        /// <summary>
        /// Forget received data, use this when a new connection is made.
        /// </summary>
        public void Clear()
        {
            buffer.Clear();
        }

        /// <summary>
        /// Parse the receive buffer. 
        /// If a message is complete call the method to process the message.
        /// The remainder is kept until the rest of the message is received.
        /// </summary>
        private void ParseMessages()
        {
            while (buffer.Count >= 4)
            {
                var messageSize = BinaryPrimitives.ReadInt32BigEndian(buffer.GetRange(0, 4).ToArray());
                if (messageSize < 0 || messageSize > MaxMessageSize)
                {
                    buffer.Clear();
                    return;
                }

                if (buffer.Count < 4 + messageSize)
                    return;

                var message = buffer.GetRange(4, messageSize).ToArray();
                buffer.RemoveRange(0, 4 + messageSize);
                if (message.Length > 0)
                    ProcessMessage(message);
            }
        }

        /// <summary>
        /// Process a message.
        /// </summary>
        /// <param name="message">the message</param>
        private void ProcessMessage(byte[] message)
        {
            if (message == null)
                return;

            try
            {
                var castMessage = CastMessage.ParseFrom(message);
                onReceiveMessage?.Invoke(castMessage);
            }
            catch (Exception)
            {
            }
        }

        /// <summary>
        /// Set the callback.
        /// </summary>
        public void SetCallback(Action<CastMessage> onReceiveMessageIn)
        {
            onReceiveMessage = onReceiveMessageIn;
        }
    }
}
