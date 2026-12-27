using System;
using System.Collections.Generic;
using System.Linq;
using ChromeCast.Desktop.AudioStreamer.Application;
using ChromeCast.Desktop.AudioStreamer.Application.Interfaces;
using ChromeCast.Desktop.AudioStreamer.Communication;
using ChromeCast.Desktop.AudioStreamer.ProtocolBuffer;
using Xunit;

namespace ChromeCast.Desktop.AudioStreamer.Test
{
    public class DeviceCommunicationTests
    {
        private const string Running = "{\"type\":\"RECEIVER_STATUS\",\"requestId\":1,\"status\":{\"applications\":[{\"appId\":\"CC1AD845\",\"sessionId\":\"session\",\"transportId\":\"transport\",\"statusText\":\"\"}]}}";
        private const string NothingRunning = "{\"type\":\"RECEIVER_STATUS\",\"requestId\":1,\"status\":{}}";
        private const string Playing = "{\"type\":\"MEDIA_STATUS\",\"requestId\":1,\"status\":[{\"mediaSessionId\":7,\"playerState\":\"PLAYING\",\"currentTime\":65}]}";
        private const string NoMedia = "{\"type\":\"MEDIA_STATUS\",\"requestId\":1,\"status\":[]}";

        private readonly DeviceCommunication communication;
        private readonly List<string> sent = new();
        private DeviceState state = DeviceState.NotConnected;
        private bool connected;
        private int closed;

        public DeviceCommunicationTests()
        {
            var application = Fake<IApplicationLogic>.Create(m =>
            {
                m["GetStreamingUrl"] = _ => "http://10.0.0.1/";
                m["GetStreamTitle"] = _ => "title";
            });
            var device = Fake<IDevice>.Create(m =>
            {
                m["GetDeviceState"] = _ => state;
                m["SetDeviceState"] = args => { state = (DeviceState)args[0]; return null; };
                m["IsConnected"] = _ => state != DeviceState.NotConnected && state != DeviceState.ConnectError && state != DeviceState.Closed;
                m["CloseConnection"] = _ => { connected = false; closed++; return null; };
            });
            communication = new DeviceCommunication(application, new FakeLogger());
            communication.SetCallback(device, OnSend, () => connected);
        }

        private void OnSend(byte[] bytes)
        {
            connected = true;
            var message = CastMessage.ParseFrom(bytes.Skip(4).ToArray());
            var type = message.PayloadUtf8.Split("\"type\":\"")[1].Split('"')[0];
            sent.Add(message.DestinationId == "transport" ? $"{type} app" : type);
        }

        private void Receive(string payload)
        {
            communication.OnReceiveMessage(new CastMessage.Builder
            {
                ProtocolVersion = CastMessage.Types.ProtocolVersion.CASTV2_1_0,
                SourceId = "receiver-0",
                DestinationId = "sender",
                Namespace = "namespace",
                PayloadType = CastMessage.Types.PayloadType.STRING,
                PayloadUtf8 = payload
            }.Build());
        }

        /// <summary>Start playing like a user does.</summary>
        private void StartPlaying()
        {
            communication.OnPlayStop_Click();
            Receive(Running);
            Receive(Playing);
            Assert.Equal(DeviceState.Playing, state);
            sent.Clear();
        }

        [Fact]
        public void KeepsAskingForTheStatusAfterAMissedReply()
        {
            StartPlaying();

            communication.GetStatus();
            Assert.Equal(new[] { "GET_STATUS app" }, sent);

            communication.GetStatus(); // No reply on the first one.
            Assert.Equal(1, closed);

            sent.Clear();
            communication.GetStatus();
            Assert.Equal(new[] { "CONNECT", "GET_STATUS" }, sent);
        }

        [Fact]
        public void KeepsPlayingWhenOnlyTheControlConnectionWasLost()
        {
            StartPlaying();
            connected = false;

            communication.GetStatus();
            Receive(Running);
            Receive(Playing);

            Assert.Equal(new[] { "CONNECT", "GET_STATUS", "CONNECT app", "GET_STATUS app" }, sent);
            Assert.Equal(DeviceState.Playing, state);
        }

        [Fact]
        public void NoticesThatTheApplicationIsGoneAfterALostConnection()
        {
            StartPlaying();
            connected = false;

            communication.GetStatus();
            Receive(NothingRunning);

            // From this state playing is resumed.
            Assert.Equal(DeviceState.Connected, state);
        }

        [Fact]
        public void IsIdleWhenThereIsNoMediaAnymore()
        {
            StartPlaying();
            Receive(NoMedia);
            Assert.Equal(DeviceState.Idle, state);
        }
    }
}
