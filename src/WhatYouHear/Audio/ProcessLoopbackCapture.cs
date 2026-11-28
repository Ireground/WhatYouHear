using System.Runtime.InteropServices;
using System.Threading;

namespace WhatYouHear.Audio
{
    /// <summary>
    /// Captures the audio of ONE app (and its child processes, e.g. Chrome's audio helper)
    /// using the Windows 10 2004+ "process loopback" API. Delivers 32-bit float interleaved stereo.
    /// </summary>
    public sealed class ProcessLoopbackCapture : IAudioSource
    {
        public int SampleRate { get; }
        public int Channels => 2;
        public event Action<float[], int> SamplesAvailable;   // samples, count (interleaved)
        public event Action<Exception> Failed;

        readonly int _pid;
        Thread _thread;
        volatile bool _stop;

        public ProcessLoopbackCapture(int processId, int sampleRate)
        {
            _pid = processId;
            SampleRate = sampleRate;
        }

        public void Start()
        {
            _stop = false;
            _thread = new Thread(Run) { IsBackground = true, Name = "WhatYouHear process capture", Priority = ThreadPriority.AboveNormal };
            _thread.SetApartmentState(ApartmentState.MTA);
            _thread.Start();
        }

        public void Stop()
        {
            _stop = true;
            _thread?.Join(2000);
            _thread = null;
        }

        public void Dispose() => Stop();

        void Run()
        {
            IAudioClient client = null;
            IAudioCaptureClient capture = null;
            IntPtr paramsPtr = IntPtr.Zero, propPtr = IntPtr.Zero, fmtPtr = IntPtr.Zero;
            var evt = new AutoResetEvent(false);
            try
            {
                // --- activation params: PROCESS_LOOPBACK, include process tree ---
                paramsPtr = Marshal.AllocHGlobal(12);
                Marshal.WriteInt32(paramsPtr, 0, 1);            // AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK
                Marshal.WriteInt32(paramsPtr, 4, _pid);         // TargetProcessId
                Marshal.WriteInt32(paramsPtr, 8, 0);            // PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE

                // PROPVARIANT (VT_BLOB) – 24 bytes on x64
                propPtr = Marshal.AllocHGlobal(24);
                for (int i = 0; i < 24; i += 4) Marshal.WriteInt32(propPtr, i, 0);
                Marshal.WriteInt16(propPtr, 0, 65);             // VT_BLOB
                Marshal.WriteInt32(propPtr, 8, 12);             // cbSize
                Marshal.WriteIntPtr(propPtr, 16, paramsPtr);    // pBlobData

                var handler = new ActivationHandler();
                Guid iid = typeof(IAudioClient).GUID;
                AudioNative.ActivateAudioInterfaceAsync("VAD\\Process_Loopback", ref iid, propPtr, handler, out _);
                if (!handler.Done.WaitOne(5000)) throw new TimeoutException("Windows did not answer the capture request.");
                if (handler.Error != null) throw handler.Error;
                client = (IAudioClient)handler.Result;

                // --- format: 32-bit float stereo at the chosen sample rate ---
                fmtPtr = Marshal.AllocHGlobal(18);
                Marshal.WriteInt16(fmtPtr, 0, 3);                               // WAVE_FORMAT_IEEE_FLOAT
                Marshal.WriteInt16(fmtPtr, 2, 2);                               // channels
                Marshal.WriteInt32(fmtPtr, 4, SampleRate);
                Marshal.WriteInt32(fmtPtr, 8, SampleRate * 8);                  // avg bytes/sec
                Marshal.WriteInt16(fmtPtr, 12, 8);                              // block align
                Marshal.WriteInt16(fmtPtr, 14, 32);                             // bits
                Marshal.WriteInt16(fmtPtr, 16, 0);                              // cbSize

                const uint LOOPBACK = 0x00020000, EVENTCALLBACK = 0x00040000,
                           AUTOCONVERTPCM = 0x80000000, SRC_DEFAULT_QUALITY = 0x08000000;
                Check(client.Initialize(0, LOOPBACK | EVENTCALLBACK | AUTOCONVERTPCM | SRC_DEFAULT_QUALITY,
                                        2_000_000, 0, fmtPtr, IntPtr.Zero), "Initialize");
                Check(client.SetEventHandle(evt.SafeWaitHandle.DangerousGetHandle()), "SetEventHandle");

                Guid capIid = typeof(IAudioCaptureClient).GUID;
                Check(client.GetService(ref capIid, out object capObj), "GetService");
                capture = (IAudioCaptureClient)capObj;

                Check(client.Start(), "Start");
                float[] buf = new float[48000 * 2];

                while (!_stop)
                {
                    evt.WaitOne(50);
                    while (!_stop)
                    {
                        Check(capture.GetNextPacketSize(out uint packet), "GetNextPacketSize");
                        if (packet == 0) break;
                        Check(capture.GetBuffer(out IntPtr data, out uint frames, out uint flags, out _, out _), "GetBuffer");
                        int count = (int)frames * 2;
                        if (buf.Length < count) buf = new float[count];
                        if ((flags & 0x2) != 0) Array.Clear(buf, 0, count);       // AUDCLNT_BUFFERFLAGS_SILENT
                        else Marshal.Copy(data, buf, 0, count);
                        capture.ReleaseBuffer(frames);
                        SamplesAvailable?.Invoke(buf, count);
                    }
                }
                client.Stop();
            }
            catch (Exception ex)
            {
                if (!_stop) Failed?.Invoke(ex);
            }
            finally
            {
                if (capture != null) Marshal.ReleaseComObject(capture);
                if (client != null) Marshal.ReleaseComObject(client);
                if (fmtPtr != IntPtr.Zero) Marshal.FreeHGlobal(fmtPtr);
                if (propPtr != IntPtr.Zero) Marshal.FreeHGlobal(propPtr);
                if (paramsPtr != IntPtr.Zero) Marshal.FreeHGlobal(paramsPtr);
                evt.Dispose();
            }
        }

        static void Check(int hr, string what)
        {
            if (hr < 0) throw new COMException($"Audio capture failed at {what} (0x{hr:X8}).", hr);
        }
    }
}
