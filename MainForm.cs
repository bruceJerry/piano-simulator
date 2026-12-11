using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace PianoApp
{
    public class MainForm : Form
    {
        // ===== 音频与状态 =====
        private readonly AudioEngine _audio = new AudioEngine();
        private bool _audioOk;
        private int _timbre;
        private int _octShift;                 // -2 .. +2
        private const int BaseMidi = 48;       // C3
        private bool _latchSustain;
        private bool _spaceSustain;

        private readonly Dictionary<int, int> _manualCount = new Dictionary<int, int>();
        private readonly Dictionary<Keys, int> _keyDownMidi = new Dictionary<Keys, int>();
        private readonly HashSet<int> _sustainedHeld = new HashSet<int>();
        private readonly HashSet<int> _hlMouse = new HashSet<int>();
        private readonly HashSet<int> _hlKeys = new HashSet<int>();
        private readonly HashSet<int> _hlPlay = new HashSet<int>();
        private bool _mouseDown;
        private int _mouseKey = -1;

        // ===== 键盘几何 =====
        private readonly List<int> _whiteMidi = new List<int>();
        private readonly List<int> _blackMidi = new List<int>();
        private readonly Dictionary<int, int> _whiteIndexOf = new Dictionary<int, int>();

        // ===== 录音 =====
        private struct RecEv { public int Midi; public double Start; public double Dur; public double Vel; }
        private bool _recording;
        private readonly Stopwatch _recSw = new Stopwatch();
        private readonly List<RecEv> _recEvents = new List<RecEv>();
        private readonly Dictionary<int, double[]> _recOpen = new Dictionary<int, double[]>(); // midi -> [start, vel]

        // ===== 播放 =====
        private sealed class PlayEv { public int Midi; public double Start; public double Dur; public double Vel; public bool On; }
        private List<PlayEv> _playlist;
        private double _playlistEnd;
        private readonly Stopwatch _playSw = new Stopwatch();
        private readonly Timer _playTimer;

        // ===== 控件 =====
        private PianoPanel _piano;
        private ComboBox _cmbTimbre, _cmbSong;
        private TrackBar _tbVol;
        private Button _btnSustain, _btnRec, _btnPlayRec, _btnClear, _btnPlaySong, _btnStopSong, _btnOctDown, _btnOctUp;
        private Label _lblOct, _lblStatus, _lblNote;
        private ToolTip _tip;

        private static readonly Dictionary<Keys, int> KeyMap = BuildKeyMap();
        private static readonly string[] HintByOffset =
        {
            "Z","S","X","D","C","V","G","B","H","N","J","M",
            "Q","2","W","3","E","R","5","T","6","Y","7","U",
            "I","9","O","0","P","[","\\","]"
        };
        private static readonly string[] NoteNames = { "C","C#","D","D#","E","F","F#","G","G#","A","A#","B" };

        public MainForm()
        {
            Text = "♪ 模拟钢琴 Piano Simulator";
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(1180, 620);
            MinimumSize = new Size(1000, 560);
            BackColor = Color.FromArgb(22, 22, 27);
            Font = new Font("微软雅黑", 9F);
            KeyPreview = true;
            DoubleBuffered = true;

            BuildKeyGeometry();
            BuildUi();

            _playTimer = new Timer { Interval = 15 };
            _playTimer.Tick += PlayTimerTick;

            _audioOk = _audio.TryOpen();
            if (!_audioOk) SetStatus("⚠ 无法打开音频设备(错误码 " + _audio.DeviceError + ")，静音运行");
            else SetStatus("键盘: Z–M 低音区 · Q–P 高音区 · 空格 延音 · ←/→ 音区");

            UpdateOctLabel();

            var bg = new System.Threading.Thread(() => Synth.PrerenderAll()) { IsBackground = true };
            bg.Priority = System.Threading.ThreadPriority.BelowNormal;
            bg.Start();
        }

        // ================= UI 构建 =================

        private void BuildUi()
        {
            _piano = new PianoPanel { Dock = DockStyle.Fill, BackColor = Color.FromArgb(18, 18, 22) };
            _piano.Paint += PianoPaint;
            _piano.MouseDown += PianoMouseDown;
            _piano.MouseMove += PianoMouseMove;
            _piano.MouseUp += PianoMouseUp;
            _piano.MouseCaptureChanged += (s, e) => PianoMouseRelease();
            Controls.Add(_piano);

            var header = new Panel { Dock = DockStyle.Top, Height = 46, BackColor = Color.FromArgb(30, 30, 38) };
            var row2 = new Panel { Dock = DockStyle.Top, Height = 42, BackColor = Color.FromArgb(25, 25, 32) };
            Controls.Add(header);
            Controls.Add(row2);

            _tip = new ToolTip();
            var lblTitle = new Label
            {
                Text = "🎹 模拟钢琴",
                Font = new Font("微软雅黑", 14F, FontStyle.Bold),
                ForeColor = Color.FromArgb(240, 240, 248),
                AutoSize = true,
                Location = new Point(14, 9),
                BackColor = Color.Transparent
            };
            header.Controls.Add(lblTitle);

            header.Controls.Add(MakeLabel("音色", 215, 14));
            _cmbTimbre = MakeCombo(new Point(258, 11), 128);
            foreach (var n in Synth.TimbreNames) _cmbTimbre.Items.Add(n);
            _cmbTimbre.SelectedIndexChanged += (s, e) =>
            {
                _timbre = Math.Max(0, _cmbTimbre.SelectedIndex);
                _audio.ReleaseAll(0.10);
                _sustainedHeld.Clear();
            };
            _cmbTimbre.SelectedIndex = 0;
            header.Controls.Add(_cmbTimbre);

            header.Controls.Add(MakeLabel("音量", 408, 14));
            _tbVol = new TrackBar
            {
                Location = new Point(448, 8),
                Width = 130,
                Minimum = 0,
                Maximum = 100,
                Value = 75,
                TickStyle = TickStyle.None,
                TabStop = false
            };
            _tbVol.ValueChanged += (s, e) => _audio.SetMaster(_tbVol.Value / 100f);
            header.Controls.Add(_tbVol);

            _btnSustain = MakeBtn("延音 关", 598, 9, 78, 28, (s, e) => { _latchSustain = !_latchSustain; UpdateSustain(); PedalCheck(); });
            header.Controls.Add(_btnSustain);

            _btnOctDown = MakeBtn("◀", 694, 9, 30, 28, (s, e) => ShiftOct(-1));
            header.Controls.Add(_btnOctDown);
            _lblOct = new Label
            {
                Text = "音区",
                ForeColor = Color.FromArgb(200, 200, 212),
                AutoSize = false,
                Size = new Size(96, 24),
                TextAlign = ContentAlignment.MiddleCenter,
                Location = new Point(726, 12),
                BackColor = Color.Transparent
            };
            header.Controls.Add(_lblOct);
            _btnOctUp = MakeBtn("▶", 824, 9, 30, 28, (s, e) => ShiftOct(1));
            header.Controls.Add(_btnOctUp);

            _btnRec = MakeBtn("● 录制", 12, 7, 74, 28, BtnRecClick);
            row2.Controls.Add(_btnRec);
            _btnPlayRec = MakeBtn("▶ 回放", 92, 7, 74, 28, (s, e) => { if (_recEvents.Count > 0 && !_recording) StartPlayback(FromRec(), "回放录音中…"); });
            row2.Controls.Add(_btnPlayRec);
            _btnClear = MakeBtn("清空", 172, 7, 54, 28, (s, e) => { if (!_recording) { _recEvents.Clear(); SetStatus("录音已清空"); } });
            row2.Controls.Add(_btnClear);

            row2.Controls.Add(MakeLabel("示范曲", 252, 13));
            _cmbSong = MakeCombo(new Point(310, 7), 118);
            foreach (var sg in Songs.All) _cmbSong.Items.Add(sg.Name);
            _cmbSong.SelectedIndex = 0;
            row2.Controls.Add(_cmbSong);
            _btnPlaySong = MakeBtn("▶ 播放", 434, 7, 70, 28, (s, e) => PlaySong());
            row2.Controls.Add(_btnPlaySong);
            _btnStopSong = MakeBtn("■ 停止", 510, 7, 66, 28, (s, e) => StopPlayback());
            row2.Controls.Add(_btnStopSong);

            _lblStatus = new Label
            {
                AutoSize = false,
                Size = new Size(400, 24),
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = Color.FromArgb(160, 160, 172),
                Location = new Point(row2.Width - 400 - 92, 9),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                BackColor = Color.Transparent
            };
            row2.Controls.Add(_lblStatus);
            _lblNote = new Label
            {
                AutoSize = false,
                Size = new Size(84, 24),
                TextAlign = ContentAlignment.MiddleRight,
                ForeColor = Color.FromArgb(255, 214, 102),
                Font = new Font("微软雅黑", 10.5F, FontStyle.Bold),
                Location = new Point(row2.Width - 88, 9),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                BackColor = Color.Transparent,
                Text = ""
            };
            row2.Controls.Add(_lblNote);

            _tip.SetToolTip(_btnSustain, "延音踏板（也可按住空格）");
            _tip.SetToolTip(_btnOctDown, "整体下移一个八度");
            _tip.SetToolTip(_btnOctUp, "整体上移一个八度");
            _tip.SetToolTip(_btnRec, "录制你弹奏的旋律");
            _tip.SetToolTip(_btnPlaySong, "自动演奏示范曲（琴键会跟着亮）");
        }

        private Button MakeBtn(string text, int x, int y, int w, int h, EventHandler onClick)
        {
            var b = new Button
            {
                Text = text,
                Location = new Point(x, y),
                Size = new Size(w, h),
                FlatStyle = FlatStyle.Flat,
                TabStop = false,
                BackColor = Color.FromArgb(44, 44, 54),
                ForeColor = Color.FromArgb(232, 232, 240),
                Cursor = Cursors.Hand,
                UseVisualStyleBackColor = false
            };
            b.FlatAppearance.BorderColor = Color.FromArgb(70, 70, 84);
            b.FlatAppearance.MouseOverBackColor = Color.FromArgb(60, 60, 74);
            b.FlatAppearance.MouseDownBackColor = Color.FromArgb(80, 80, 96);
            b.Click += onClick;
            return b;
        }

        private Label MakeLabel(string text, int x, int y)
        {
            return new Label { Text = text, ForeColor = Color.FromArgb(190, 190, 202), AutoSize = true, Location = new Point(x, y), BackColor = Color.Transparent };
        }

        private ComboBox MakeCombo(Point p, int w)
        {
            return new ComboBox
            {
                Location = p,
                Width = w,
                FlatStyle = FlatStyle.Flat,
                DropDownStyle = ComboBoxStyle.DropDownList,
                BackColor = Color.FromArgb(44, 44, 54),
                ForeColor = Color.FromArgb(232, 232, 240),
                TabStop = false
            };
        }

        private void SetStatus(string s) { _lblStatus.Text = s; }

        private static string NoteName(int m) => NoteNames[m % 12] + (m / 12 - 1);

        // ================= 键盘几何 =================

        private void BuildKeyGeometry()
        {
            for (int m = 48; m <= 84; m++)
            {
                int pc = m % 12;
                if (pc == 1 || pc == 3 || pc == 6 || pc == 8 || pc == 10) _blackMidi.Add(m);
                else { _whiteIndexOf[m] = _whiteMidi.Count; _whiteMidi.Add(m); }
            }
        }

        private static string Hint(int offset) => offset >= 0 && offset < HintByOffset.Length ? HintByOffset[offset] : null;

        private int HitTest(int x, int y)
        {
            var rect = _piano.ClientSize;
            int whites = _whiteMidi.Count;
            if (whites == 0 || rect.Width <= 0) return -1;
            double kw = rect.Width / (double)whites;
            int blackH = (int)(rect.Height * 0.62);
            if (y < blackH)
            {
                double bw = kw * 0.62;
                foreach (var b in _blackMidi)
                {
                    int wi = _whiteIndexOf[b + 1];
                    double left = wi * kw - bw / 2;
                    if (x >= left && x <= left + bw) return b;
                }
            }
            int idx = (int)(x / kw);
            if (idx < 0) idx = 0;
            if (idx >= whites) idx = whites - 1;
            return _whiteMidi[idx];
        }

        // ================= 绘制 =================

        private void PianoPaint(object s, PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            var rect = _piano.ClientRectangle;
            using (var bg = new LinearGradientBrush(rect, Color.FromArgb(30, 30, 38), Color.FromArgb(14, 14, 18), LinearGradientMode.Vertical))
                g.FillRectangle(bg, rect);
            int whites = _whiteMidi.Count;
            if (whites == 0 || rect.Width < 10 || rect.Height < 10) return;
            double kw = rect.Width / (double)whites;
            int baseMidi = BaseMidi + _octShift * 12;
            int H = rect.Height;

            for (int i = 0; i < whites; i++)
            {
                int m = _whiteMidi[i];
                var r = new RectangleF((float)(i * kw + 1), 0, (float)(kw - 2), H - 1);
                bool active = _hlMouse.Contains(m) || _hlKeys.Contains(m) || _hlPlay.Contains(m);
                DrawWhiteKey(g, r, active, m, m - baseMidi);
            }
            double bw = kw * 0.62;
            int bh = (int)(H * 0.62);
            foreach (var b in _blackMidi)
            {
                int wi = _whiteIndexOf[b + 1];
                var r = new RectangleF((float)(wi * kw - bw / 2), 0, (float)bw, bh);
                bool active = _hlMouse.Contains(b) || _hlKeys.Contains(b) || _hlPlay.Contains(b);
                DrawBlackKey(g, r, active, b, b - baseMidi);
            }
        }

        private void DrawWhiteKey(Graphics g, RectangleF r, bool active, int midi, int offset)
        {
            using (var path = RoundedBottom(r, 6))
            {
                using (var lgb = new LinearGradientBrush(r,
                    active ? Color.FromArgb(224, 240, 255) : Color.FromArgb(252, 252, 254),
                    active ? Color.FromArgb(146, 199, 255) : Color.FromArgb(226, 228, 236),
                    LinearGradientMode.Vertical))
                    g.FillPath(lgb, path);
                using (var pen = new Pen(Color.FromArgb(110, 112, 124)))
                    g.DrawPath(pen, path);
            }
            string hint = Hint(offset);
            if (hint != null)
            {
                using (var f = new Font("Consolas", 8.5F, FontStyle.Bold))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center })
                using (var br = new SolidBrush(active ? Color.FromArgb(40, 80, 140) : Color.FromArgb(120, 124, 136)))
                    g.DrawString(hint, f, br, new RectangleF(r.X, r.Bottom - 42, r.Width, 16), sf);
            }
            using (var fn = new Font("微软雅黑", 7.5F))
            using (var sf2 = new StringFormat { Alignment = StringAlignment.Center })
            using (var br2 = new SolidBrush(active ? Color.FromArgb(30, 60, 110) : Color.FromArgb(150, 152, 162)))
                g.DrawString(NoteName(midi), fn, br2, new RectangleF(r.X, r.Bottom - 24, r.Width, 14), sf2);
        }

        private void DrawBlackKey(Graphics g, RectangleF r, bool active, int midi, int offset)
        {
            using (var path = RoundedBottom(r, 4))
            {
                using (var lgb = new LinearGradientBrush(r,
                    active ? Color.FromArgb(110, 175, 255) : Color.FromArgb(58, 58, 70),
                    active ? Color.FromArgb(52, 110, 210) : Color.FromArgb(10, 10, 14),
                    LinearGradientMode.Vertical))
                    g.FillPath(lgb, path);
                using (var pen = new Pen(Color.FromArgb(0, 0, 0)))
                    g.DrawPath(pen, path);
            }
            string hint = Hint(offset);
            if (hint != null)
            {
                using (var f = new Font("Consolas", 7F, FontStyle.Bold))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center })
                using (var br = new SolidBrush(active ? Color.FromArgb(225, 238, 255) : Color.FromArgb(130, 132, 144)))
                    g.DrawString(hint, f, br, new RectangleF(r.X, r.Bottom - 20, r.Width, 14), sf);
            }
        }

        private static GraphicsPath RoundedBottom(RectangleF r, float rad)
        {
            var p = new GraphicsPath();
            float d = rad * 2;
            if (d * 2 > r.Width || d * 2 > r.Height) { p.AddRectangle(r); return p; }
            p.AddLine(r.Left, r.Top, r.Right, r.Top);
            p.AddLine(r.Right, r.Top, r.Right, r.Bottom - d);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddLine(r.Right - d, r.Bottom, r.Left + d, r.Bottom);
            p.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        // ================= 弹奏核心 =================

        private void PlayNote(int midi, double vel)
        {
            var data = Synth.Get(_timbre, midi);
            double atk = _timbre == 4 ? 0.05 : 0.003;
            _audio.NoteOn(midi, data, _timbre == 4, vel, atk);
        }

        private void PressNote(int midi, double vel, bool fromKeys)
        {
            if (midi < 12 || midi > 108) return;
            _manualCount.TryGetValue(midi, out int c);
            _manualCount[midi] = c + 1;
            if (c == 0)
            {
                (fromKeys ? _hlKeys : _hlMouse).Add(midi);
                PlayNote(midi, vel);
                if (_recording)
                {
                    double now = _recSw.Elapsed.TotalMilliseconds;
                    double[] old;
                    if (_recOpen.TryGetValue(midi, out old))
                        _recEvents.Add(new RecEv { Midi = midi, Start = old[0], Dur = Math.Max(60, now - old[0]), Vel = old[1] });
                    _recOpen[midi] = new[] { now, vel };
                }
                _lblNote.Text = "♪ " + NoteName(midi);
                _piano.Invalidate();
            }
        }

        private void ReleaseNote(int midi, bool fromKeys)
        {
            if (!_manualCount.TryGetValue(midi, out int c) || c <= 0) return;
            c--;
            if (c == 0) _manualCount.Remove(midi); else _manualCount[midi] = c;
            if (c > 0) return;

            (fromKeys ? _hlKeys : _hlMouse).Remove(midi);
            bool sustain = _latchSustain || _spaceSustain;
            if (sustain) _sustainedHeld.Add(midi);
            else _audio.NoteOff(midi, _timbre == 4 ? 0.12 : 0.08);

            if (_recording)
            {
                double[] o;
                if (_recOpen.TryGetValue(midi, out o))
                {
                    double now = _recSw.Elapsed.TotalMilliseconds;
                    _recEvents.Add(new RecEv { Midi = midi, Start = o[0], Dur = Math.Max(60, now - o[0]), Vel = o[1] });
                    _recOpen.Remove(midi);
                }
            }
            _piano.Invalidate();
        }

        private void PedalCheck()
        {
            if (_latchSustain || _spaceSustain) return;
            if (_sustainedHeld.Count > 0)
            {
                foreach (var m in _sustainedHeld)
                    _audio.NoteOff(m, _timbre == 4 ? 0.15 : 0.10);
                _sustainedHeld.Clear();
            }
        }

        private void ReleaseAllManual()
        {
            foreach (var kv in _manualCount)
                _audio.NoteOff(kv.Key, 0.06);
            _manualCount.Clear();
            _keyDownMidi.Clear();
            _sustainedHeld.Clear();
            _hlMouse.Clear();
            _hlKeys.Clear();
            _mouseKey = -1;
            _mouseDown = false;
            _piano.Invalidate();
        }

        private void ShiftOct(int d)
        {
            int ns = Math.Max(-2, Math.Min(2, _octShift + d));
            if (ns == _octShift) return;
            ReleaseAllManual();
            _octShift = ns;
            UpdateOctLabel();
        }

        private void UpdateOctLabel()
        {
            int b = BaseMidi + _octShift * 12;
            _lblOct.Text = "音区 " + NoteName(b) + "–" + NoteName(b + 28);
            _piano.Invalidate();
        }

        private void UpdateSustain()
        {
            bool on = _latchSustain || _spaceSustain;
            _btnSustain.Text = on ? "延音 开" : "延音 关";
            _btnSustain.BackColor = on ? Color.FromArgb(62, 111, 176) : Color.FromArgb(44, 44, 54);
        }

        // ================= 鼠标 =================

        private void PianoMouseDown(object s, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            _mouseDown = true;
            MousePress(e.X, e.Y);
        }

        private void PianoMouseMove(object s, MouseEventArgs e)
        {
            if (_mouseDown) MousePress(e.X, e.Y);
        }

        private void PianoMouseUp(object s, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) PianoMouseRelease();
        }

        private void PianoMouseRelease()
        {
            if (_mouseKey >= 0) { ReleaseNote(_mouseKey, false); _mouseKey = -1; }
            _mouseDown = false;
        }

        private void MousePress(int x, int y)
        {
            int midi = HitTest(x, y);
            if (midi != _mouseKey)
            {
                if (_mouseKey >= 0) ReleaseNote(_mouseKey, false);
                _mouseKey = midi;
                if (midi >= 0)
                {
                    double f = Math.Min(1.0, y / (double)(_piano.ClientSize.Height * 0.62));
                    double vel = 0.55 + 0.42 * f;   // 按得越靠下越响
                    PressNote(midi, vel, false);
                }
            }
        }

        // ================= 键盘 =================

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Space)
            {
                if (!_spaceSustain) { _spaceSustain = true; UpdateSustain(); }
                e.Handled = true; e.SuppressKeyPress = true;
                return;
            }
            if (e.KeyCode == Keys.Left) { ShiftOct(-1); e.Handled = true; e.SuppressKeyPress = true; return; }
            if (e.KeyCode == Keys.Right) { ShiftOct(1); e.Handled = true; e.SuppressKeyPress = true; return; }
            if (KeyMap.TryGetValue(e.KeyCode, out int off))
            {
                if (!_keyDownMidi.ContainsKey(e.KeyCode))
                {
                    int midi = BaseMidi + _octShift * 12 + off;
                    _keyDownMidi[e.KeyCode] = midi;
                    PressNote(midi, 0.92, true);
                }
                e.Handled = true; e.SuppressKeyPress = true;
            }
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            base.OnKeyUp(e);
            if (e.KeyCode == Keys.Space)
            {
                _spaceSustain = false;
                UpdateSustain();
                PedalCheck();
                e.Handled = true;
                return;
            }
            if (_keyDownMidi.TryGetValue(e.KeyCode, out int midi))
            {
                _keyDownMidi.Remove(e.KeyCode);
                ReleaseNote(midi, true);
                e.Handled = true;
            }
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            ReleaseAllManual();
            if (_spaceSustain) { _spaceSustain = false; UpdateSustain(); }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            StopPlayback();
            _audio.ReleaseAll(0.05);
            _audio.Dispose();
        }

        // ================= 录音 / 播放 =================

        private void BtnRecClick(object s, EventArgs e)
        {
            if (!_recording)
            {
                _recEvents.Clear();
                _recOpen.Clear();
                _recording = true;
                _recSw.Restart();
                _btnRec.Text = "■ 停止";
                _btnRec.BackColor = Color.FromArgb(122, 30, 38);
                SetStatus("录制中… 弹奏将被记录");
            }
            else FinishRecording();
        }

        private void FinishRecording()
        {
            _recording = false;
            _recSw.Stop();
            double now = _recSw.Elapsed.TotalMilliseconds;
            foreach (var kv in _recOpen)
                _recEvents.Add(new RecEv { Midi = kv.Key, Start = kv.Value[0], Dur = Math.Max(80, now - kv.Value[0]), Vel = kv.Value[1] });
            _recOpen.Clear();
            _btnRec.Text = "● 录制";
            _btnRec.BackColor = Color.FromArgb(44, 44, 54);
            SetStatus("已录制 " + _recEvents.Count + " 个音符，点击 ▶ 回放 试听");
        }

        private List<PlayEv> FromRec()
        {
            var list = new List<PlayEv>();
            foreach (var r in _recEvents)
                list.Add(new PlayEv { Midi = r.Midi, Start = r.Start, Dur = r.Dur, Vel = r.Vel });
            return list;
        }

        private void PlaySong()
        {
            var sg = Songs.All[Math.Max(0, _cmbSong.SelectedIndex)];
            var list = new List<PlayEv>();
            foreach (var n in sg.Notes)
                list.Add(new PlayEv { Midi = n.Midi, Start = n.Start * sg.SecPerBeat * 1000, Dur = n.Dur * sg.SecPerBeat * 1000, Vel = 0.9 });
            StartPlayback(list, "示范播放: " + sg.Name);
        }

        private void StartPlayback(List<PlayEv> evs, string label)
        {
            StopPlayback();
            if (evs.Count == 0) return;
            evs.Sort((a, b) => a.Start.CompareTo(b.Start));
            _playlist = evs;
            _playlistEnd = 0;
            foreach (var ev in evs)
            {
                ev.On = false;
                if (ev.Start + ev.Dur > _playlistEnd) _playlistEnd = ev.Start + ev.Dur;
            }
            _playSw.Restart();
            _playTimer.Start();
            SetStatus(label);
        }

        private void StopPlayback()
        {
            if (_playTimer != null && _playTimer.Enabled) _playTimer.Stop();
            _playlist = null;
            _audio.ReleaseAll(0.08);
            if (_hlPlay.Count > 0) { _hlPlay.Clear(); _piano.Invalidate(); }
            if (!_recording) SetStatus("就绪");
        }

        private void PlayTimerTick(object s, EventArgs e)
        {
            var pl = _playlist;
            if (pl == null) return;
            double t = _playSw.Elapsed.TotalMilliseconds;
            bool dirty = false;
            for (int i = 0; i < pl.Count; i++)
            {
                var ev = pl[i];
                if (!ev.On && ev.Start <= t)
                {
                    ev.On = true;
                    PlayNote(ev.Midi, ev.Vel);
                    _hlPlay.Add(ev.Midi);
                    dirty = true;
                }
                else if (ev.On && ev.Start + ev.Dur <= t)
                {
                    _audio.NoteOff(ev.Midi, _timbre == 4 ? 0.10 : 0.06);
                    _hlPlay.Remove(ev.Midi);
                    dirty = true;
                }
            }
            if (dirty) _piano.Invalidate();
            if (t > _playlistEnd + 350) StopPlayback();
        }

        // ================= 键位表 =================

        private static Dictionary<Keys, int> BuildKeyMap()
        {
            var map = new Dictionary<Keys, int>
            {
                { Keys.Z, 0 }, { Keys.S, 1 }, { Keys.X, 2 }, { Keys.D, 3 }, { Keys.C, 4 },
                { Keys.V, 5 }, { Keys.G, 6 }, { Keys.B, 7 }, { Keys.H, 8 }, { Keys.N, 9 },
                { Keys.J, 10 }, { Keys.M, 11 },
                { Keys.Oemcomma, 12 }, { Keys.L, 13 }, { Keys.OemPeriod, 14 },
                { Keys.OemSemicolon, 15 }, { Keys.OemQuestion, 16 },
                { Keys.Q, 12 }, { Keys.D2, 13 }, { Keys.W, 14 }, { Keys.D3, 15 }, { Keys.E, 16 },
                { Keys.R, 17 }, { Keys.D5, 18 }, { Keys.T, 19 }, { Keys.D6, 20 }, { Keys.Y, 21 },
                { Keys.D7, 22 }, { Keys.U, 23 }, { Keys.I, 24 }, { Keys.D9, 25 }, { Keys.O, 26 },
                { Keys.D0, 27 }, { Keys.P, 28 },
                { Keys.OemOpenBrackets, 29 }, { Keys.OemBackslash, 30 }, { Keys.OemCloseBrackets, 31 }
            };
            return map;
        }
    }

    internal sealed class PianoPanel : Panel
    {
        public PianoPanel()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        }
    }
}
