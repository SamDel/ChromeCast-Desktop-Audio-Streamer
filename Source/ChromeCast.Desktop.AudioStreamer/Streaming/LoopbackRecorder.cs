using System;
using System.Linq;
using System.Collections.Generic;
using ChromeCast.Desktop.AudioStreamer.Streaming.Interfaces;
using NAudio.Wave;
using System.Timers;
using ChromeCast.Desktop.AudioStreamer.Application.Interfaces;
using System.Threading;
using NAudio.CoreAudioApi;

namespace ChromeCast.Desktop.AudioStreamer.Streaming
{
    public class LoopbackRecorder : ILoopbackRecorder
    {
        WasapiCapture soundIn;
        private Action<byte[], WaveFormat> dataAvailableCallback;
        private bool isRecording = false;
        WaveFormat waveFormat;
        IMainForm mainForm;
        DateTime latestDataAvailable;
        System.Timers.Timer dataAvailableTimer;
        System.Timers.Timer getDevicesTimer;
        private readonly ILogger logger;
        Thread eventThread;
        BufferBlock bufferCaptured, bufferSend;
        readonly object bufferSwapSync = new();

        public LoopbackRecorder(ILogger loggerIn)
        {
            logger = loggerIn;
        }

        /// <summary>
        /// Start
        /// </summary>
        public void Start(IMainForm mainFormIn, Action<byte[], WaveFormat> dataAvailableCallbackIn, Action clearMp3BufferIn)
        {
            if (mainFormIn == null || dataAvailableCallbackIn == null)
                return;

            getDevicesTimer = new System.Timers.Timer
            {
                Interval = 15000,
                Enabled = true
            };
            getDevicesTimer.Elapsed += new ElapsedEventHandler(DoStart);
            getDevicesTimer.Start();

            dataAvailableCallback = dataAvailableCallbackIn;
            mainForm = mainFormIn;
            DoStart(null, null);
        }

        /// <summary>
        /// Do start.
        /// </summary>
        private void DoStart(object sender, ElapsedEventArgs e)
        {
            GetDevices();
            if (!isRecording)
            {
                StartRecording();
            }
        }

        /// <summary>
        /// Start recording.
        /// </summary>
        public void StartRecording()
        {
            if (isRecording)
                return;

            StartSilenceCheckTimer();
            StartRecordingDevice();
        }

        /// <summary>
        /// Get the recording device, the callback should be called when the recording device is there.
        /// </summary>
        public void StartRecordingDevice()
        {
            if (mainForm == null)
                return;

            mainForm.GetRecordingDevice();
        }

        /// <summary>
        /// New recording data is available, distribute the data.
        /// </summary>
        private void OnDataAvailable(object sender, WaveInEventArgs e)
        {
            if (soundIn == null || soundIn.WaveFormat == null)
                return;

            latestDataAvailable = DateTime.Now;

            if (dataAvailableCallback != null)
            {
                lock (bufferSwapSync)
                {
                    bufferCaptured?.Add(e.Buffer, e.BytesRecorded);
                }
            }
        }

        /// <summary>
        /// Stop recording.
        /// </summary>
        public void StopRecording()
        {
            isRecording = false;
            CloseSoundIn();
        }

        /// <summary>
        /// Stop capturing and release the device.
        /// </summary>
        private void CloseSoundIn()
        {
            var oldSoundIn = soundIn;
            soundIn = null;
            if (oldSoundIn == null)
                return;

            oldSoundIn.DataAvailable -= OnDataAvailable;
            oldSoundIn.RecordingStopped -= OnRecordingStopped;
            try
            {
                oldSoundIn.StopRecording();
                oldSoundIn.Dispose();
            }
            catch (Exception ex)
            {
                logger.Log(ex, "Error closing the recording device:");
            }
        }

        /// <summary>
        /// Get the recording device.
        /// </summary>
        public void GetDevices()
        {
            if (mainForm == null)
                return;

            var enumerator = new MMDeviceEnumerator();
            var enumDevices = enumerator.EnumerateAudioEndPoints(DataFlow.All, DeviceState.Active);
            var devices = ConvertDevices(enumDevices);
            if (devices.Count > 0)
            {
                mainForm.AddRecordingDevices(devices, GetDefaultDevice(enumerator, devices));
            }
        }

        /// <summary>
        /// Get the default device, or the first device if there's no default output device.
        /// </summary>
        private RecordingDevice GetDefaultDevice(MMDeviceEnumerator enumerator, List<RecordingDevice> devices)
        {
            try
            {
                if (enumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia))
                {
                    var id = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia).ID;
                    return devices.FirstOrDefault(d => d.ID == id) ?? devices[0];
                }
            }
            catch (Exception ex)
            {
                logger.Log(ex, "Error getting the default device:");
            }
            return devices[0];
        }

        private List<RecordingDevice> ConvertDevices(MMDeviceCollection devices)
        {
            List<RecordingDevice> result = new();
            foreach (var device in devices)
            {
                // Skip a device that can't be used, the other devices are still usable.
                try
                {
                    result.Add(ConvertDevice(device));
                }
                catch (Exception ex)
                {
                    logger.Log(ex, "Error reading a recording device:");
                }
            }
            return result;
        }

        private static RecordingDevice ConvertDevice(MMDevice device)
        {
            if (device == null)
                return null;

            return new RecordingDevice { 
                Name = device.FriendlyName, 
                ID = device.ID, 
                Flow = device.DataFlow, 
                SampleRate = device.AudioClient.MixFormat.SampleRate, 
                Channels = device.AudioClient.MixFormat.Channels };
        }

        /// <summary>
        /// Start recording on the device in the parameter.
        /// </summary>
        /// <param name="recordingDevice">the device to start recording</param>
        /// <returns>true if the recording is started, or false</returns>
        public bool StartRecordingSetDevice(RecordingDevice audioDevice)
        {
            if (audioDevice == null)
            {
                logger.Log(Properties.Strings.MessageBox_NoRecordingDevices);
                return false;
            }

            try
            {
                MMDevice recordingDevice = null;
                var enumerator = new MMDeviceEnumerator();
                var enumDevices = enumerator.EnumerateAudioEndPoints(DataFlow.All, DeviceState.Active);
                foreach (var enumDevice in enumDevices)
                {
                    if (enumDevice.ID == audioDevice.ID)
                        recordingDevice = enumDevice;
                }

                if (recordingDevice == null)
                    return false;

                if (recordingDevice.DataFlow == DataFlow.Render)
                {
                    soundIn = new WasapiLoopbackCapture(recordingDevice);
                }
                else
                {
                    soundIn = new WasapiCapture(recordingDevice);
                }


                var selectedFormat = mainForm.GetSelectedStreamFormat();
                var convertMultiChannelToStereo = mainForm.GetConvertMultiChannelToStereo();
                var nrChannels = convertMultiChannelToStereo ? soundIn.WaveFormat.Channels : 2;
                switch (selectedFormat)
                {
                    case Classes.SupportedStreamFormat.Wav:
                        soundIn.WaveFormat = new WaveFormat(44100, 16, nrChannels);
                        break;
                    case Classes.SupportedStreamFormat.Mp3_320:
                    case Classes.SupportedStreamFormat.Mp3_128:
                        soundIn.WaveFormat = new WaveFormat(soundIn.WaveFormat.SampleRate, 16, 2);
                        break;
                    case Classes.SupportedStreamFormat.Wav_16bit:
                        soundIn.WaveFormat = new WaveFormat(soundIn.WaveFormat.SampleRate, 16, nrChannels);
                        break;
                    case Classes.SupportedStreamFormat.Wav_24bit:
                        soundIn.WaveFormat = new WaveFormat(soundIn.WaveFormat.SampleRate, 24, nrChannels);
                        break;
                    case Classes.SupportedStreamFormat.Wav_32bit:
                        soundIn.WaveFormat = new WaveFormat(soundIn.WaveFormat.SampleRate, 32, nrChannels);
                        break;
                    default:
                        break;
                }
                waveFormat = soundIn.WaveFormat;
                logger.Log($"Stream format set to {waveFormat.Encoding} {waveFormat.SampleRate} {waveFormat.BitsPerSample} bit");
                soundIn.DataAvailable += OnDataAvailable;
                soundIn.RecordingStopped += OnRecordingStopped;

                var bytesPerSecond = soundIn.WaveFormat.SampleRate * soundIn.WaveFormat.Channels * (soundIn.WaveFormat.BitsPerSample / 8);
                lock (bufferSwapSync)
                {
                    bufferCaptured = new BufferBlock() { Data = new byte[bytesPerSecond / 2] };
                    bufferSend = new BufferBlock() { Data = new byte[bytesPerSecond / 2] };
                }
                isRecording = true;
                soundIn.StartRecording();

                eventThread = new Thread(EventThread)
                {
                    Name = "Loopback Event Thread",
                    IsBackground = true
                };
                eventThread.Start(new WeakReference<LoopbackRecorder>(this));

                return true;
            }
            catch (Exception ex)
            {
                logger.Log(ex, "Error initializing the recording device:");
                StopRecording();
            }

            return false;
        }

        /// <summary>
        /// Thread for the data captured events.
        /// </summary>
        /// <param name="param"></param>
        private static void EventThread(object param)
        {
            var thisRef = (WeakReference<LoopbackRecorder>)param;
            var lastErrorLogged = DateTime.MinValue;
            while (true)
            {
                if (!thisRef.TryGetTarget(out LoopbackRecorder recorder) || recorder == null)
                {
                    // Instance is dead
                    return;
                }

                // Stop when the recording has stopped, or when a new recording (with a new thread) is started.
                if (!recorder.isRecording || recorder.eventThread != Thread.CurrentThread)
                {
                    return;
                }

                try
                {
                    recorder.SendCapturedData();
                }
                catch (Exception ex)
                {
                    // An error while handling the data shouldn't end the recording.
                    if ((DateTime.Now - lastErrorLogged).TotalSeconds > 10)
                    {
                        lastErrorLogged = DateTime.Now;
                        recorder.logger.Log(ex, "Error streaming the recorded data:");
                    }
                }

                Thread.Sleep(1);
            }
        }

        /// <summary>
        /// Distribute the data that's captured since the last call.
        /// </summary>
        private void SendCapturedData()
        {
            SwapBuffer();
            if (bufferSend.Used > 0)
            {
                var bytes = bufferSend.Data.Take(bufferSend.Used).ToArray();
                bufferSend.Used = 0;
                dataAvailableCallback(bytes, waveFormat);
                mainForm.ShowWavMeterValue(bytes);
            }
        }

        /// <summary>
        /// Recording has stopped.
        /// </summary>
        private void OnRecordingStopped(object sender, StoppedEventArgs e)
        {
            // This event can arrive after a new recording is started.
            if (isRecording && sender == soundIn)
            {
                logger.Log($"Recording Stopped {e.Exception?.Message}");
                StopRecording();
            }
        }

        /// <summary>
        /// Start a timer that checks for silence (nothing recorded).
        /// </summary>
        private void StartSilenceCheckTimer()
        {
            if (dataAvailableTimer == null)
            {
                latestDataAvailable = DateTime.Now;
                dataAvailableTimer = new System.Timers.Timer
                {
                    Interval = 1000,
                    Enabled = true
                };
                dataAvailableTimer.Elapsed += new ElapsedEventHandler(OnCheckForSilence);
                dataAvailableTimer.Start();
            }
        }

        /// <summary>
        /// If there's nothing recorded for a while, stream silence to keep the connection alive.
        /// </summary>
        private void OnCheckForSilence(object sender, ElapsedEventArgs e)
        {
            if (dataAvailableCallback == null)
                return;

            if ((DateTime.Now - latestDataAvailable).TotalSeconds > 5)
            {
                latestDataAvailable = DateTime.Now;
                var silence = new WavGenerator().GetSilenceBytes(1);
                dataAvailableCallback(silence, waveFormat);
                logger.Log($"Check For Silence: Send Silence ({(DateTime.Now - latestDataAvailable).TotalSeconds})");
            }
            if ((DateTime.Now - latestDataAvailable).TotalSeconds > 2)
            {
                logger.Log($"Check For Silence: {(DateTime.Now - latestDataAvailable).TotalSeconds}");
            }
        }

        private void SwapBuffer()
        {
            lock (bufferSwapSync)
            {
                var tmp = bufferCaptured;
                bufferCaptured = bufferSend;
                bufferSend = tmp;
            }
        }

        public void Dispose()
        {
            StopRecording();
            dataAvailableTimer?.Close();
            dataAvailableTimer?.Dispose();
            getDevicesTimer?.Close();
            getDevicesTimer?.Dispose();
        }

        public void Restart()
        {
            StopRecording();
            DoStart(null, null);
        }
    }
}
