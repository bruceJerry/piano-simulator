using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace PianoApp
{
    /// <summary>
    /// 基于 winmm waveOut 的软件混音器：持续流式输出，支持多音符合成（和弦）、
    /// 攻击包络、释放淡出、延音与主音量控制。纯 Win32 API，无第三方依赖。
    ///
    /// 关键实现点：WAVEHDR 头分配在非托管内存（地址稳定、不会被 GC 移动），
    /// 数据缓冲区用 GCHandle 固定；回调里用头指针本身匹配已完成缓冲区，
    /// 混音后立刻重新排队，形成连续音频流。
    /// </summary>
    public sealed class AudioEngine : IDisposable
    {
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

        [StructLayout(LayoutKind.Sequential)]
        private struct WAVEHDR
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

        private delegate void WaveOutProc(IntPtr hwo, uint uMsg, IntPtr dwInstance, IntPtr dwParam1, IntPtr dwParam2);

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

        private const int WOM_DONE = 0x3BD;
        private const int WAVE_MAPPER = -1;
        private const int CALLBACK_FUNCTION = 0x30000;
        private const int SR = 44100;
        private const int BufferCount = 4;
        private const int FramesPerBuffer = 441;          // 10 ms per buffer
        private const int BytesPerBuffer = FramesPerBuffer * 4;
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
        private readonly float[] _mix = new float[FramesPerBuffer];
        private WaveOutProc _callback;   // 防止委托被 GC 回收
        private GCHandle[] _pins;
        private byte[][] _buffers;
        private IntPtr[] _hdrPtrs;       // 非托管 WAVEHDR，地址稳定
        private int _hdrSize;
        private IntPtr _hwo;
        private bool _open;
        private float _master = 0.75f;

        public int DeviceError { get; private set; }

        public bool TryOpen()
        {
            var fmt = new WAVEFORMATEX
            {
                wFormatTag = 1, nChannels = 2, nSamplesPerSec = SR,
                nAvgBytesPerSec = SR * 4, nBlockAlign = 4, wBitsPerSample = 16, cbSize = 0
            };
            try
            {
                _callback = Callback;
                int r = waveOutOpen(out _hwo, WAVE_MAPPER, ref fmt, _callback, IntPtr.Zero, CALLBACK_FUNCTION);
                if (r != 0) { DeviceError = r; return false; }
            }
            catch
            {
                DeviceError = -1;
                return false;
            }

            _buffers = new byte[BufferCount][];
            _pins = new GCHandle[BufferCount];
            _hdrPtrs = new IntPtr[BufferCount];
            _hdrSize = Marshal.SizeOf(typeof(WAVEHDR));

            _open = true;   // 先置位，保证最初的 WOM_DONE 也会被处理并重新排队
            for (int i = 0; i < BufferCount; i++)
            {
                _buffers[i] = new byte[BytesPerBuffer];
                Array.Clear(_buffers[i], 0, BytesPerBuffer);
                _pins[i] = GCHandle.Alloc(_buffers[i], GCHandleType.Pinned);

                _hdrPtrs[i] = Marshal.AllocHGlobal(_hdrSize);
                var hdr = new WAVEHDR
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
                // 同音重触发：旧声快速淡出，避免爆音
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

        private void Callback(IntPtr hwo, uint uMsg, IntPtr dwInstance, IntPtr dwParam1, IntPtr dwParam2)
        {
            if (uMsg != WOM_DONE || !_open) return;
            // dwParam1 是刚刚播完的 WAVEHDR 的非托管地址，用它匹配缓冲区索引
            for (int i = 0; i < BufferCount; i++)
            {
                if (_hdrPtrs[i] == dwParam1)
                {
                    MixInto(_buffers[i]);
                    waveOutWrite(hwo, _hdrPtrs[i], _hdrSize);
                    return;
                }
            }
        }

        private void MixInto(byte[] buf)
        {
            lock (_sync)
            {
                Array.Clear(_mix, 0, FramesPerBuffer);
                for (int vi = _voices.Count - 1; vi >= 0; vi--)
                {
                    var v = _voices[vi];
                    var d = v.Data;
                    int len = d.Length;
                    double g = v.Gain;
                    bool dead = false;
                    for (int i = 0; i < FramesPerBuffer; i++)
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
                        _mix[i] += d[v.Pos] * (float)g;
                        v.Pos++;
                    }
                    v.Gain = g;
                    if (dead) _voices.RemoveAt(vi);
                }

                double m = _master;
                int bi = 0;
                for (int i = 0; i < FramesPerBuffer; i++)
                {
                    double s = _mix[i] * m;
                    if (s > 1.0) s = 1.0; else if (s < -1.0) s = -1.0;
                    short sv = (short)(s * 32760);
                    buf[bi++] = (byte)sv;
                    buf[bi++] = (byte)((uint)sv >> 8);
                    buf[bi++] = (byte)sv;
                    buf[bi++] = (byte)((uint)sv >> 8);
                }
            }
        }

        public void Dispose()
        {
            if (!_open) return;
            _open = false;
            try
            {
                waveOutReset(_hwo);
                if (_hdrPtrs != null)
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
    }
}
