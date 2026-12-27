using System.Threading.Tasks;
using ChromeCast.Desktop.AudioStreamer.Application;
using ChromeCast.Desktop.AudioStreamer.Classes;
using NAudio.Wave;
using Xunit;

namespace ChromeCast.Desktop.AudioStreamer.Test
{
    public class ApplicationBufferTests
    {
        [Theory]
        [InlineData(SupportedStreamFormat.Mp3_320, 40000, 0)]
        [InlineData(SupportedStreamFormat.Mp3_320, 40000, 4)]
        [InlineData(SupportedStreamFormat.Mp3_128, 16000, 0)]
        [InlineData(SupportedStreamFormat.Mp3_128, 16000, 4)]
        [InlineData(SupportedStreamFormat.Wav, 176400, 0)]
        public async Task StartsWithAboutTwoSecondsPlusTheExtraBuffer(SupportedStreamFormat format, int bytesPerSecond, int extraSeconds)
        {
            byte[] startBuffer = null;
            var device = Fake<IDevice>.Create(m => m["OnRecordingDataAvailable"] = args => { startBuffer = (byte[])args[0]; return null; });
            var buffer = new ApplicationBuffer();
            buffer.SetExtraBufferInSeconds(extraSeconds);
            for (int i = 0; i < 400; i++)
                buffer.AddToBuffer(new byte[bytesPerSecond / 10], new WaveFormat(44100, 16, 2), 1000, format);

            await Task.Run(() => buffer.SendStartupBuffer(device, format)).WaitAsync(System.TimeSpan.FromSeconds(5));

            Assert.InRange((double)startBuffer.Length / bytesPerSecond, extraSeconds + 1.9, extraSeconds + 2.2);
        }
    }
}
