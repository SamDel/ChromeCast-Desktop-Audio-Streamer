using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ChromeCast.Desktop.AudioStreamer.Communication;
using Xunit;

namespace ChromeCast.Desktop.AudioStreamer.Test
{
    public class DeviceReceiveBufferTests
    {
        private readonly List<string> received = new();
        private readonly DeviceReceiveBuffer buffer = new();
        private readonly ChromeCastMessages messages = new();

        public DeviceReceiveBufferTests()
        {
            buffer.SetCallback(message => received.Add(message.PayloadUtf8));
        }

        /// <summary>A real message, as it is sent over the wire. The title makes it as long as needed.</summary>
        private byte[] Message(int requestId, int titleLength = 0)
        {
            var message = messages.GetLoadMessage("http://10.0.0.1/", "source", "destination", requestId, new string('x', titleLength));
            return messages.MessageToByteArray(message);
        }

        private async Task Receive(params byte[][] reads)
        {
            var work = Task.Run(() => { foreach (var read in reads) buffer.OnReceive(read); });
            Assert.True(await Task.WhenAny(work, Task.Delay(3000)) == work, "Parsing never finished");
            await work;
        }

        private void AssertRequests(params int[] ids)
        {
            Assert.Equal(ids.Length, received.Count);
            Assert.All(ids.Zip(received), pair => Assert.Contains($"\"requestId\":{pair.First}", pair.Second));
        }

        [Fact]
        public async Task ReadsASingleMessage()
        {
            await Receive(Message(1));
            AssertRequests(1);
        }

        [Fact]
        public async Task ReadsEveryMessageOfOneRead()
        {
            await Receive(Message(1).Concat(Message(2, 40)).Concat(Message(3)).ToArray());
            AssertRequests(1, 2, 3);
        }

        [Fact]
        public async Task ReadsAMessageLongerThanOneRead()
        {
            await Receive(Message(1, 5000).Chunk(2048).ToArray());
            AssertRequests(1);
        }

        [Fact]
        public async Task ReadsMessagesThatArriveByteByByte()
        {
            await Receive(Message(1).Concat(Message(2)).Chunk(1).ToArray());
            AssertRequests(1, 2);
        }

        [Fact]
        public async Task ANewConnectionStartsClean()
        {
            await Receive(Message(1).Take(20).ToArray());
            buffer.Clear();
            await Receive(Message(2));
            AssertRequests(2);
        }

        [Fact]
        public async Task ANonsenseLengthDoesNotBlockLaterMessages()
        {
            await Receive(new byte[] { 0xff, 0xff, 0xff, 0xff, 1, 2, 3 }, new byte[] { 0x7f, 0xff, 0xff, 0xff }, Message(4));
            AssertRequests(4);
        }
    }
}
