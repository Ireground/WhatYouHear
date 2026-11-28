using System.Diagnostics;
using NAudio.Wave;

namespace WhatYouHear.Audio
{
    /// <summary>
    /// Keeps a capture source running (so the meters move before you hit record)
    /// and writes it to a WAV file while recording. Audio is written exactly as captured.
    /// Windows sends nothing while an app is silent, so gaps are filled with real silence
    /// to keep the recording in time with what you heard.
    /// </summary>
    public sealed class CaptureEngine : IDisposable
    {
        readonly object _lock = new object();
        IAudioSource _source;
        WaveFileWriter _writer;
        int _bits = 32;
        readonly Stopwatch _clock = new Stopwatch();
        long _framesWritten;
        long _lastDataTicks;
        bool _paused;
        Timer _gapTimer;
        float[] _zeros = new float[4800 * 8];
        float[] _conv = new float[96000];

        // meters (read + reset by UI)
        float _peakL, _peakR;
        public bool ClippedSinceReset;
        public string CurrentPath { get; private set; }
        public bool IsRecording => _writer != null;
        public bool IsPaused => _paused;
        public int SampleRate => _source?.SampleRate ?? 0;
        public int Channels => _source?.Channels ?? 0;
        public TimeSpan Recorded => SampleRate == 0 ? TimeSpan.Zero : TimeSpan.FromSeconds((double)_framesWritten / SampleRate);
        public long LastAudioTicks;   // Environment.TickCount64 of the last non-silent block

        public event Action<string> Error;

        public void SetSource(IAudioSource src)
        {
            StopRecording();
            var old = _source;
            _source = null;
            if (old != null) { old.SamplesAvailable -= OnSamples; old.Dispose(); }
            if (src == null) return;
            src.SamplesAvailable += OnSamples;
            src.Failed += ex => Error?.Invoke(ex.Message);
            _source = src;
            src.Start();
        }

        public (float l, float r) TakePeaks()
        {
            lock (_lock)
            {
                var p = (_peakL, _peakR);
                _peakL = _peakR = 0;
                return p;
            }
        }

        public void StartRecording(string path, int bits)
        {
            if (_source == null) throw new InvalidOperationException("Pick something to record first.");
            lock (_lock)
            {
                _bits = bits;
                var fmt = bits == 32
                    ? WaveFormat.CreateIeeeFloatWaveFormat(_source.SampleRate, _source.Channels)
                    : new WaveFormat(_source.SampleRate, bits, _source.Channels);
                _writer = new WaveFileWriter(path, fmt);
                CurrentPath = path;
                _framesWritten = 0;
                _paused = false;
                _clock.Restart();
                _lastDataTicks = _clock.ElapsedTicks;
                ClippedSinceReset = false;
            }
            _gapTimer = new Timer(_ => FillGap(), null, 100, 100);
        }

        public void SetPaused(bool paused)
        {
            lock (_lock)
            {
                if (_writer == null || paused == _paused) return;
                _paused = paused;
                if (paused) _clock.Stop();
                else { _clock.Start(); _lastDataTicks = _clock.ElapsedTicks; }
            }
        }

        /// <summary>Stops and returns the finished file path (or null).</summary>
        public string StopRecording()
        {
            _gapTimer?.Dispose();
            _gapTimer = null;
            lock (_lock)
            {
                if (_writer == null) return null;
                _writer.Dispose();
                _writer = null;
                _paused = false;
                _clock.Stop();
                var p = CurrentPath;
                CurrentPath = null;
                return p;
            }
        }

        void OnSamples(float[] buf, int count)
        {
            int ch = _source?.Channels ?? 2;
            float pl = 0, pr = 0;
            bool loud = false;
            for (int i = 0; i + ch - 1 < count; i += ch)
            {
                float a = Math.Abs(buf[i]);
                float b = ch > 1 ? Math.Abs(buf[i + 1]) : a;
                if (a > pl) pl = a;
                if (b > pr) pr = b;
            }
            if (pl > 0.0001f || pr > 0.0001f) loud = true;
            if (loud) LastAudioTicks = Environment.TickCount64;

            lock (_lock)
            {
                if (pl > _peakL) _peakL = pl;
                if (pr > _peakR) _peakR = pr;
                if (_writer == null || _paused) return;
                if (pl > 1f || pr > 1f) ClippedSinceReset = true;
                Write(buf, count);
                _lastDataTicks = _clock.ElapsedTicks;
            }
        }

        void Write(float[] buf, int count)
        {
            if (_bits == 32)
                _writer.WriteSamples(buf, 0, count);         // float: kept exactly, even above 0 dBFS
            else
            {
                if (_conv.Length < count) _conv = new float[count];
                for (int i = 0; i < count; i++) _conv[i] = Math.Clamp(buf[i], -1f, 0.99997f);
                _writer.WriteSamples(_conv, 0, count);
            }
            _framesWritten += count / Math.Max(1, _source.Channels);
        }

        void FillGap()
        {
            lock (_lock)
            {
                if (_writer == null || _paused || _source == null) return;
                long now = _clock.ElapsedTicks;
                double sinceData = (now - _lastDataTicks) / (double)Stopwatch.Frequency;
                if (sinceData < 0.15) return;
                int rate = _source.SampleRate, ch = _source.Channels;
                long expected = (long)(_clock.Elapsed.TotalSeconds * rate) - rate / 50;   // keep 20 ms headroom
                long missing = expected - _framesWritten;
                while (missing > 0)
                {
                    int frames = (int)Math.Min(missing, _zeros.Length / ch);
                    Write(_zeros, frames * ch);
                    missing -= frames;
                }
            }
        }

        public void Dispose()
        {
            StopRecording();
            SetSource(null);
        }
    }
}
