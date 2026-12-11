using System;
using System.Collections.Generic;

namespace PianoApp
{
    /// <summary>
    /// 音色合成器：全部音色由算法实时合成（加法合成/方波/卡普拉斯-斯特朗拨弦），
    /// 结果按 (音色, 音高) 缓存。无任何音频素材文件依赖。
    /// </summary>
    public static class Synth
    {
        public const int SR = 44100;
        public static readonly string[] TimbreNames = { "钢琴", "电钢琴", "音乐盒", "八比特", "管风琴", "吉他" };

        private static readonly object _lock = new object();
        private static readonly Dictionary<long, float[]> _cache = new Dictionary<long, float[]>();

        public static float[] Get(int timbre, int midi)
        {
            long key = timbre * 1000L + midi;
            lock (_lock)
            {
                float[] v;
                if (_cache.TryGetValue(key, out v)) return v;
            }
            float[] data = Render(timbre, midi);
            lock (_lock) { _cache[key] = data; }
            return data;
        }

        public static void PrerenderAll()
        {
            for (int t = 0; t < TimbreNames.Length; t++)
                for (int m = 24; m <= 100; m++)
                    Get(t, m);
        }

        private static float[] Render(int timbre, int midi)
        {
            double f = 440.0 * Math.Pow(2.0, (midi - 69) / 12.0);
            switch (timbre)
            {
                case 1: return RenderEPiano(f, midi);
                case 2: return RenderMusicBox(f, midi);
                case 3: return RenderChip(f);
                case 4: return RenderOrgan(f);
                case 5: return RenderGuitar(f, midi);
                default: return RenderPiano(f, midi);
            }
        }

        // ---- 钢琴：多泛音 + 高次泛音快衰减 + 敲击噪声 ----
        private static float[] RenderPiano(double f, int midi)
        {
            double dur = Clamp(4.2 - midi * 0.030, 1.6, 4.2);
            int n = (int)(dur * SR);
            var buf = new float[n];
            double decay = Clamp(1.0 + midi * 0.022, 1.0, 3.2);
            int maxH = (int)(17000 / f);
            if (maxH > 14) maxH = 14;
            if (maxH < 1) maxH = 1;
            var rnd = new Random(midi * 7 + 1);
            for (int i = 0; i < n; i++)
            {
                double t = i / (double)SR;
                double s = 0;
                for (int k = 1; k <= maxH; k++)
                {
                    double a = 1.0 / Math.Pow(k, 1.4);
                    double dk = decay * (1.0 + 0.4 * (k - 1));
                    s += a * Math.Sin(2 * Math.PI * f * k * t + k * 0.25) * Math.Exp(-dk * t);
                }
                double nz = (rnd.NextDouble() * 2 - 1) * Math.Exp(-t * 90) * 0.3;
                double att = Math.Min(1.0, t / 0.004);
                buf[i] = (float)((s + nz) * att);
            }
            Normalize(buf, 0.85f, true);
            return buf;
        }

        // ---- 电钢琴：柔和泛音 + 金属泛音点 ----
        private static float[] RenderEPiano(double f, int midi)
        {
            double dur = Clamp(3.8 - midi * 0.02, 2.0, 3.8);
            int n = (int)(dur * SR);
            var buf = new float[n];
            double decay = Clamp(0.9 + midi * 0.018, 0.9, 2.6);
            double[] amps = { 1.0, 0.38, 0.16, 0.07 };
            for (int i = 0; i < n; i++)
            {
                double t = i / (double)SR;
                double s = 0;
                for (int k = 0; k < amps.Length; k++)
                {
                    double dk = decay * (1.0 + 0.35 * k);
                    s += amps[k] * Math.Sin(2 * Math.PI * f * (k + 1) * t) * Math.Exp(-dk * t);
                }
                double fb = f * 4.1;
                if (fb < 16000) s += 0.09 * Math.Sin(2 * Math.PI * fb * t) * Math.Exp(-t * 5.0);
                double att = Math.Min(1.0, t / 0.006);
                buf[i] = (float)(s * att);
            }
            Normalize(buf, 0.8f, true);
            return buf;
        }

        // ---- 音乐盒：正弦为主 + 闪光泛音 ----
        private static float[] RenderMusicBox(double f, int midi)
        {
            int n = (int)(2.2 * SR);
            var buf = new float[n];
            double decay = 1.6 + midi * 0.01;
            for (int i = 0; i < n; i++)
            {
                double t = i / (double)SR;
                double s = Math.Sin(2 * Math.PI * f * t) * Math.Exp(-decay * t)
                         + 0.30 * Math.Sin(2 * Math.PI * f * 2 * t) * Math.Exp(-decay * 1.6 * t)
                         + 0.10 * Math.Sin(2 * Math.PI * f * 4 * t) * Math.Exp(-decay * 2.4 * t);
                double fb = f * 6.24;
                if (fb < 17000) s += 0.06 * Math.Sin(2 * Math.PI * fb * t) * Math.Exp(-t * 14);
                double att = Math.Min(1.0, t / 0.003);
                buf[i] = (float)(s * att);
            }
            Normalize(buf, 0.72f, true);
            return buf;
        }

        // ---- 八比特：方波快速衰减 ----
        private static float[] RenderChip(double f)
        {
            int n = (int)(0.7 * SR);
            var buf = new float[n];
            double phase = 0;
            for (int i = 0; i < n; i++)
            {
                double t = i / (double)SR;
                phase += f / SR;
                if (phase >= 1.0) phase -= 1.0;
                double sq = phase < 0.5 ? 1.0 : -1.0;
                double env = Math.Exp(-4.5 * t);
                double att = Math.Min(1.0, t / 0.002);
                buf[i] = (float)(sq * env * att * 0.7);
            }
            Normalize(buf, 0.6f, true);
            return buf;
        }

        // ---- 管风琴：持续循环（32 周期相位连续无缝循环，长音按住不放） ----
        private static float[] RenderOrgan(double f)
        {
            int cycle = Math.Max(4, (int)Math.Round(SR / f));
            int n = cycle * 32;
            var buf = new float[n];
            double[] harm = { 1, 2, 4, 8, 16 };
            double[] amp = { 1.0, 0.45, 0.30, 0.16, 0.08 };
            for (int i = 0; i < n; i++)
            {
                double t = i / (double)SR;
                double s = 0;
                for (int k = 0; k < harm.Length; k++)
                {
                    double hf = f * harm[k];
                    if (hf > 17000) continue;
                    s += amp[k] * Math.Sin(2 * Math.PI * hf * t);
                }
                buf[i] = (float)s;
            }
            Normalize(buf, 0.5f, false);
            return buf;
        }

        // ---- 吉他：Karplus-Strong 物理拨弦模型 ----
        private static float[] RenderGuitar(double f, int midi)
        {
            int delay = Math.Max(2, (int)Math.Round(SR / f));
            int n = (int)(2.8 * SR);
            var buf = new float[n];
            var rnd = new Random(midi * 31 + 9);
            var line = new float[delay];
            for (int i = 0; i < delay; i++) line[i] = (float)(rnd.NextDouble() * 2 - 1);
            double p = Math.Exp(-1.0 / (f * 2.0));
            for (int i = 0; i < n; i++)
            {
                int idx = i % delay;
                float y = line[idx];
                buf[i] = y;
                int idx2 = (i + 1) % delay;
                line[idx] = (float)((y + line[idx2]) * 0.5 * p);
            }
            int a = (int)(0.0015 * SR);
            for (int i = 0; i < a && i < n; i++) buf[i] *= i / (float)a;
            Normalize(buf, 0.72f, true);
            return buf;
        }

        private static void Normalize(float[] buf, float target, bool endFade)
        {
            double peak = 0;
            for (int i = 0; i < buf.Length; i++)
            {
                double a = Math.Abs(buf[i]);
                if (a > peak) peak = a;
            }
            if (peak > 0.0001)
            {
                float g = target / (float)peak;
                for (int i = 0; i < buf.Length; i++) buf[i] *= g;
            }
            if (endFade) EndFade(buf, 90);
        }

        private static void EndFade(float[] buf, int ms)
        {
            int len = ms * SR / 1000;
            if (len * 2 > buf.Length) len = buf.Length / 2;
            if (len <= 0) return;
            int start = buf.Length - len;
            for (int i = 0; i < len; i++)
                buf[start + i] *= (float)(1.0 - i / (double)len);
        }

        private static double Clamp(double v, double lo, double hi) => v < lo ? lo : (v > hi ? hi : v);
    }
}
