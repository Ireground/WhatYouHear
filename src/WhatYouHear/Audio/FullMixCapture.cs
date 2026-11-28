using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace WhatYouHear.Audio
{
    public interface IAudioSource : IDisposable
    {
        int SampleRate { get; }
        int Channels { get; }
        event Action<float[], int> SamplesAvailable;
        event Action<Exception> Failed;
        void Start();
        void Stop();
    }

    /// <summary>Everything that goes to one output device (speakers/headphones/interface).</summary>
    public sealed class FullMixCapture : IAudioSource
    {
        readonly WasapiLoopbackCapture _cap;
        readonly bool _isFloat;
        readonly int _bits;
        float[] _buf = new float[96000];

        public int SampleRate { get; }
        public int Channels { get; }
        public event Action<float[], int> SamplesAvailable;
        public event Action<Exception> Failed;

        public FullMixCapture(MMDevice device)
        {
            _cap = new WasapiLoopbackCapture(device);
            var f = _cap.WaveFormat;
            SampleRate = f.SampleRate;
            Channels = f.Channels;
            _bits = f.BitsPerSample;
            _isFloat = f.Encoding == WaveFormatEncoding.IeeeFloat ||
                       (f is WaveFormatExtensible ext && ext.SubFormat == new Guid("00000003-0000-0010-8000-00aa00389b71"));
            _cap.DataAvailable += OnData;
            _cap.RecordingStopped += (s, e) => { if (e.Exception != null) Failed?.Invoke(e.Exception); };
        }

        void OnData(object sender, WaveInEventArgs e)
        {
            int bytesPer = _bits / 8;
            int count = e.BytesRecorded / bytesPer;
            if (_buf.Length < count) _buf = new float[count];
            var b = e.Buffer;
            if (_isFloat && _bits == 32)
                Buffer.BlockCopy(b, 0, _buf, 0, count * 4);
            else if (_bits == 16)
                for (int i = 0; i < count; i++) _buf[i] = BitConverter.ToInt16(b, i * 2) / 32768f;
            else if (_bits == 24)
                for (int i = 0; i < count; i++)
                {
                    int o = i * 3;
                    int v = (b[o] << 8 | b[o + 1] << 16 | b[o + 2] << 24) >> 8;
                    _buf[i] = v / 8388608f;
                }
            else if (_bits == 32)
                for (int i = 0; i < count; i++) _buf[i] = BitConverter.ToInt32(b, i * 4) / 2147483648f;
            else return;
            SamplesAvailable?.Invoke(_buf, count);
        }

        public void Start() => _cap.StartRecording();
        public void Stop() { try { _cap.StopRecording(); } catch { } }
        public void Dispose() { Stop(); _cap.Dispose(); }
    }
}
