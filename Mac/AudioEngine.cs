using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace PianoApp
{
    /// <summary>
    /// 跨平台音频引擎（纯 Win32 / macOS 系统框架，无第三方依赖）：
    /// - Windows: winmm waveOut 流式混音（WAVEHDR 用非托管内存，回调后立即重排队）
    /// - macOS:   AudioToolbox AudioQueue 流式混音（AudioQueueBuffer 回调后立即重排队）
    /// 两侧共享同一套 Voice 混音核心，支持和弦、攻击包络、释放淡出、延音、主音量。
    /// </summary>
    public sealed class AudioEngine : IDisposable
    {
        private const int SR = 44100;
        private const int Frames = 441;               // 10 ms
        private const int BytesPerBuffer = Frames * 4; // 16bit 立体声
        private const int BufferCount = 4;
        private const int MaxVoices = 24;

        private sealed class Voice
        {
            public int Midi;
            public float[] Data = Array.Empty<float>();
            public bool Loop;
            public int Pos;
            public double Gain;
            public double GainTarget;
            public double AttackPerFrame;
            public bool Releasing;
            public double ReleasePerFrame;
        }

        private readonly object _sync = new object();
        private readonly List<Voice> _voices = new List<Voice>();
        private readonly float[] _acc = new float[Frames];
        private readonly short[] _out = new short[Frames * 2];
        private float _master = 0.75f;
        private bool _open;

        public int DeviceError { get; private set; }

        public bool TryOpen()
        {
            try
            {
                if (OperatingSystem.IsWindows()) return OpenWinmm();
                if (OperatingSystem.IsMacOS()) return OpenAudioQueue();
                DeviceError = -2;
                return false;
            }
            catch
            {
                DeviceError = -1;
                return false;
            }
        }

        public void SetMaster(float v)
        {
            if (v < 0) v = 0;
            if (v > 1.4f) v = 1.4f;
            lock (_sync) _master = v;
        }

        public void NoteOn(int midi, float[] data, bool loop, double vel, double attackSec)
        {
            if (data == null || data.Length == 0) return;
            lock (_sync)
            {
                for (int i = _voices.Count - 1; i >= 0; i--)
                {
                    var v = _voices[i];
                    if (v.Midi == midi && !v.Releasing)
                    {
                        v.Releasing = true;
                        v.ReleasePerFrame = 1.0 / (SR * 0.03);
                    }
                }
                if (_voices.Count >= MaxVoices)
                {
                    var old = _voices[0];
                    old.Releasing = true;
                    if (old.ReleasePerFrame <= 0) old.ReleasePerFrame = 1.0 / (SR * 0.05);
                }
                _voices.Add(new Voice
                {
                    Midi = midi,
                    Data = data,
                    Loop = loop,
                    Pos = 0,
                    Gain = 0.0,
                    GainTarget = Math.Max(0.02, vel),
                    AttackPerFrame = vel / Math.Max(0.001, SR * attackSec)
                });
            }
        }

        public void NoteOff(int midi, double fadeSec)
        {
            lock (_sync)
            {
                double r = 1.0 / Math.Max(0.02, SR * fadeSec);
                foreach (var v in _voices)
                {
                    if (v.Midi == midi && !v.Releasing)
                    {
                        v.Releasing = true;
                        v.ReleasePerFrame = r;
                    }
                }
            }
        }

        public void ReleaseAll(double fadeSec)
        {
            lock (_sync)
            {
                double r = 1.0 / Math.Max(0.02, SR * fadeSec);
                foreach (var v in _voices)
                {
                    if (!v.Releasing) { v.Releasing = true; v.ReleasePerFrame = r; }
                }
            }
        }

        /// <summary>混音 10ms，返回 16bit 交错立体声 short[]（复用内部缓冲，回调线程内立即消费）。</summary>
        private short[] MixInto()
        {
            lock (_sync)
            {
                Array.Clear(_acc, 0, Frames);
                for (int vi = _voices.Count - 1; vi >= 0; vi--)
                {
                    var v = _voices[vi];
                    var d = v.Data;
                    int len = d.Length;
                    double g = v.Gain;
                    bool dead = false;
                    for (int i = 0; i < Frames; i++)
                    {
                        if (v.AttackPerFrame > 0)
                        {
                            g += v.AttackPerFrame;
                            if (g >= v.GainTarget) { g = v.GainTarget; v.AttackPerFrame = 0; }
                        }
                        if (v.Releasing)
                        {
                            g -= v.ReleasePerFrame;
                            if (g <= 0) { dead = true; break; }
                        }
                        if (v.Pos >= len)
                        {
                            if (v.Loop) v.Pos = 0;
                            else { dead = true; break; }
                        }
                        _acc[i] += d[v.Pos] * (float)g;
                        v.Pos++;
                    }
                    v.Gain = g;
                    if (dead) _voices.RemoveAt(vi);
                }

                double m = _master;
                int oi = 0;
                for (int i = 0; i < Frames; i++)
                {
                    double s = _acc[i] * m;
                    if (s > 1.0) s = 1.0; else if (s < -1.0) s = -1.0;
                    short sv = (short)(s * 32760);
                    _out[oi++] = sv;
                    _out[oi++] = sv;
                }
                return _out;
            }
        }

        // ==================== Windows: winmm waveOut ====================

        private delegate void WaveOutProc(IntPtr hwo, uint uMsg, IntPtr dwInstance, IntPtr dwParam1, IntPtr dwParam2);

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct WAVEFORMATEX
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        private const int WOM_DONE = 0x3BD;
        private const int WAVE_MAPPER = -1;
        private const int CALLBACK_FUNCTION = 0x30000;

        [DllImport("winmm.dll")]
        private static extern int waveOutOpen(out IntPtr hwo, int uDeviceID, ref WAVEFORMATEX pwfx, WaveOutProc dwCallback, IntPtr dwInstance, int fdwOpen);
        [DllImport("winmm.dll")]
        private static extern int waveOutClose(IntPtr hwo);
        [DllImport("winmm.dll")]
        private static extern int waveOutPrepareHeader(IntPtr hwo, IntPtr pwh, int cbwh);
        [DllImport("winmm.dll")]
        private static extern int waveOutUnprepareHeader(IntPtr hwo, IntPtr pwh, int cbwh);
        [DllImport("winmm.dll")]
        private static extern int waveOutWrite(IntPtr hwo, IntPtr pwh, int cbwh);
        [DllImport("winmm.dll")]
        private static extern int waveOutReset(IntPtr hwo);

        private WaveOutProc _callback;
        private GCHandle[] _pins;
        private byte[][] _buffers;
        private IntPtr[] _hdrPtrs;
        private int _hdrSize;
        private IntPtr _hwo;

        private bool OpenWinmm()
        {
            var fmt = new WAVEFORMATEX
            {
                wFormatTag = 1, nChannels = 2, nSamplesPerSec = SR,
                nAvgBytesPerSec = SR * 4, nBlockAlign = 4, wBitsPerSample = 16, cbSize = 0
            };
            _callback = WinCallback;
            int r = waveOutOpen(out _hwo, WAVE_MAPPER, ref fmt, _callback, IntPtr.Zero, CALLBACK_FUNCTION);
            if (r != 0) { DeviceError = r; return false; }

            _buffers = new byte[BufferCount][];
            _pins = new GCHandle[BufferCount];
            _hdrPtrs = new IntPtr[BufferCount];
            _hdrSize = Marshal.SizeOf(typeof(WinHdr));
            _open = true;
            for (int i = 0; i < BufferCount; i++)
            {
                _buffers[i] = new byte[BytesPerBuffer];
                Array.Clear(_buffers[i], 0, BytesPerBuffer);
                _pins[i] = GCHandle.Alloc(_buffers[i], GCHandleType.Pinned);
                _hdrPtrs[i] = Marshal.AllocHGlobal(_hdrSize);
                var hdr = new WinHdr
                {
                    lpData = _pins[i].AddrOfPinnedObject(),
                    dwBufferLength = (uint)BytesPerBuffer
                };
                Marshal.StructureToPtr(hdr, _hdrPtrs[i], false);
                waveOutPrepareHeader(_hwo, _hdrPtrs[i], _hdrSize);
                waveOutWrite(_hwo, _hdrPtrs[i], _hdrSize);
            }
            return true;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WinHdr
        {
            public IntPtr lpData;
            public uint dwBufferLength;
            public uint dwBytesRecorded;
            public IntPtr dwUser;
            public uint dwFlags;
            public uint dwLoops;
            public IntPtr lpNext;
            public IntPtr reserved;
        }

        private void WinCallback(IntPtr hwo, uint uMsg, IntPtr dwInstance, IntPtr dwParam1, IntPtr dwParam2)
        {
            if (uMsg != WOM_DONE || !_open) return;
            for (int i = 0; i < BufferCount; i++)
            {
                if (_hdrPtrs[i] == dwParam1)
                {
                    short[] s = MixInto();
                    var buf = _buffers[i];
                    int bi = 0;
                    for (int k = 0; k < s.Length; k++)
                    {
                        short v = s[k];
                        buf[bi++] = (byte)v;
                        buf[bi++] = (byte)((uint)v >> 8);
                    }
                    waveOutWrite(hwo, _hdrPtrs[i], _hdrSize);
                    return;
                }
            }
        }

        private void DisposeWinmm()
        {
            try
            {
                waveOutReset(_hwo);
                for (int i = 0; i < BufferCount; i++)
                    waveOutUnprepareHeader(_hwo, _hdrPtrs[i], _hdrSize);
                waveOutClose(_hwo);
            }
            catch { }
            if (_hdrPtrs != null)
                foreach (var p in _hdrPtrs)
                    if (p != IntPtr.Zero) Marshal.FreeHGlobal(p);
            _hdrPtrs = null;
            if (_pins != null)
                foreach (var p in _pins)
                    if (p.IsAllocated) p.Free();
            _pins = null;
            _buffers = null;
        }

        // ==================== macOS: AudioToolbox AudioQueue ====================

        private const string AQDll = "/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox";

        private delegate void AQOutputCallback(IntPtr inUserData, IntPtr inAQ, IntPtr inBuffer);

        [StructLayout(LayoutKind.Sequential)]
        private struct ASBD
        {
            public double mSampleRate;
            public uint mFormatID;
            public uint mFormatFlags;
            public uint mBytesPerPacket;
            public uint mFramesPerPacket;
            public uint mBytesPerFrame;
            public uint mChannelsPerFrame;
            public uint mBitsPerChannel;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct AQBuffer
        {
            public uint mNumberPacketDescriptions;
            public IntPtr mPacketDescriptions;
            public uint mAudioDataByteSize;
            public IntPtr mAudioData;
            public IntPtr mUserData;
        }

        [DllImport(AQDll)]
        private static extern int AudioQueueNewOutput(ref ASBD inFormat, AQOutputCallback inCallbackProc, IntPtr inUserData, IntPtr inCallbackRunLoop, IntPtr inCallbackRunLoopMode, uint inFlags, out IntPtr outAQ);
        [DllImport(AQDll)]
        private static extern int AudioQueueAllocateBuffer(IntPtr inAQ, uint inBufferByteSize, out IntPtr outBuffer);
        [DllImport(AQDll)]
        private static extern int AudioQueueEnqueueBuffer(IntPtr inAQ, IntPtr inBuffer, uint inNumPacketDescs, IntPtr inPacketDescs);
        [DllImport(AQDll)]
        private static extern int AudioQueueStart(IntPtr inAQ, IntPtr inStartTime);
        [DllImport(AQDll)]
        private static extern int AudioQueueStop(IntPtr inAQ, bool inImmediate);
        [DllImport(AQDll)]
        private static extern int AudioQueueDispose(IntPtr inAQ, bool inImmediate);

        private AQOutputCallback _aqCallback;
        private IntPtr _aq;
        private IntPtr[] _aqBufs;
        private IntPtr[] _aqData;

        private bool OpenAudioQueue()
        {
            _aqCallback = AQCallback;
            var fmt = new ASBD
            {
                mSampleRate = SR,
                mFormatID = 0x6C70636D,        // 'lpcm'
                mFormatFlags = 2 | 4 | 8,      // little-endian | signed int | packed
                mBytesPerPacket = 4,
                mFramesPerPacket = 1,
                mBytesPerFrame = 4,
                mChannelsPerFrame = 2,
                mBitsPerChannel = 16
            };
            int r = AudioQueueNewOutput(ref fmt, _aqCallback, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out _aq);
            if (r != 0) { DeviceError = r; return false; }

            _aqBufs = new IntPtr[BufferCount];
            _aqData = new IntPtr[BufferCount];
            _open = true;
            for (int i = 0; i < BufferCount; i++)
            {
                r = AudioQueueAllocateBuffer(_aq, (uint)BytesPerBuffer, out _aqBufs[i]);
                if (r != 0) { DeviceError = r; return false; }
                var hdr = Marshal.PtrToStructure<AQBuffer>(_aqBufs[i]);
                _aqData[i] = hdr.mAudioData;
                AQFill(_aqBufs[i], i);   // 初始静音
                AudioQueueEnqueueBuffer(_aq, _aqBufs[i], 0, IntPtr.Zero);
            }
            r = AudioQueueStart(_aq, IntPtr.Zero);
            if (r != 0) { DeviceError = r; return false; }
            return true;
        }

        private void AQFill(IntPtr bufRef, int idx)
        {
            short[] s = MixInto();
            Marshal.Copy(s, 0, _aqData[idx], s.Length);
            // mAudioDataByteSize 位于 64 位布局的偏移 16
            Marshal.WriteInt32(bufRef, 16, BytesPerBuffer);
        }

        private void AQCallback(IntPtr inUserData, IntPtr inAQ, IntPtr inBuffer)
        {
            if (!_open) return;
            for (int i = 0; i < BufferCount; i++)
            {
                if (_aqBufs != null && _aqBufs[i] == inBuffer)
                {
                    AQFill(inBuffer, i);
                    AudioQueueEnqueueBuffer(inAQ, inBuffer, 0, IntPtr.Zero);
                    return;
                }
            }
        }

        // ==================== 释放 ====================

        public void Dispose()
        {
            if (!_open) return;
            _open = false;
            try
            {
                if (OperatingSystem.IsWindows()) DisposeWinmm();
                else if (OperatingSystem.IsMacOS())
                {
                    AudioQueueStop(_aq, true);
                    AudioQueueDispose(_aq, true);
                }
            }
            catch { }
        }
    }
}
