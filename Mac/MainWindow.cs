using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace PianoApp
{
    public class MainWindow : Window
    {
        // ===== 音频与状态 =====
        private readonly AudioEngine _audio = new AudioEngine();
        private int _timbre;
        private int _octShift;
        private const int BaseMidi = 48;
        private bool _latchSustain;
        private bool _spaceSustain;

        private readonly Dictionary<int, int> _manualCount = new Dictionary<int, int>();
        private readonly Dictionary<string, int> _keyDownMidi = new Dictionary<string, int>();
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
        private readonly List<Geometry> _whiteGeos = new List<Geometry>();
        private readonly List<Geometry> _blackGeos = new List<Geometry>();
        private double _geoW, _geoH;
        private int _geoShift;

        // ===== 录音 =====
        private struct RecEv { public int Midi; public double Start; public double Dur; public double Vel; }
        private bool _recording;
        private readonly Stopwatch _recSw = new Stopwatch();
        private readonly List<RecEv> _recEvents = new List<RecEv>();
        private readonly Dictionary<int, double[]> _recOpen = new Dictionary<int, double[]>();

        // ===== 播放 =====
        private sealed class PlayEv { public int Midi; public double Start; public double Dur; public double Vel; public bool On; }
        private List<PlayEv> _playlist;
        private double _playlistEnd;
        private readonly Stopwatch _playSw = new Stopwatch();
        private readonly DispatcherTimer _playTimer;

        // ===== 控件 =====
        private PianoPanel _piano;
        private ComboBox _cmbTimbre, _cmbSong;
        private Slider _tbVol;
        private Button _btnSustain, _btnRec, _btnPlayRec, _btnClear, _btnPlaySong, _btnStop, _btnOctDn, _btnOctUp;
        private TextBlock _lblOct, _lblStatus, _lblNote;

        // ===== 画刷 / 字体 =====
        private static readonly IBrush FgBrush = new SolidColorBrush(Color.FromRgb(240, 240, 248));
        private static readonly IBrush LblBrush = new SolidColorBrush(Color.FromRgb(160, 160, 172));
        private static readonly IBrush NoteBrush = new SolidColorBrush(Color.FromRgb(255, 214, 102));
        private static readonly IBrush BtnBg = new SolidColorBrush(Color.FromRgb(44, 44, 54));
        private static readonly IBrush BtnFg = new SolidColorBrush(Color.FromRgb(232, 232, 240));
        private static readonly IBrush AccentBg = new SolidColorBrush(Color.FromRgb(62, 111, 176));
        private static readonly IBrush RecBg = new SolidColorBrush(Color.FromRgb(122, 30, 38));
        private static readonly IBrush PanelBg = new SolidColorBrush(Color.FromRgb(20, 20, 25));
        private static readonly IBrush WhiteIdle = new SolidColorBrush(Color.FromRgb(250, 250, 252));
        private static readonly IBrush WhiteActive = new SolidColorBrush(Color.FromRgb(160, 205, 255));
        private static readonly IBrush BlackIdle = new SolidColorBrush(Color.FromRgb(24, 24, 30));
        private static readonly IBrush BlackActive = new SolidColorBrush(Color.FromRgb(90, 160, 255));
        private static readonly IBrush KeyPenBrush = new SolidColorBrush(Color.FromRgb(110, 112, 124));
        private static readonly IBrush HintIdle = new SolidColorBrush(Color.FromRgb(120, 124, 136));
        private static readonly IBrush HintActive = new SolidColorBrush(Color.FromRgb(40, 80, 140));
        private static readonly IBrush NoteLabelIdle = new SolidColorBrush(Color.FromRgb(150, 152, 162));
        private static readonly IBrush BlackHintIdle = new SolidColorBrush(Color.FromRgb(130, 132, 144));
        private static readonly IBrush BlackHintActive = new SolidColorBrush(Color.FromRgb(225, 238, 255));
        private static readonly Pen KeyPen = new Pen(KeyPenBrush, 1);
        private static readonly Pen BlackPen = new Pen(new SolidColorBrush(Color.FromRgb(0, 0, 0)), 1);
        private static readonly Typeface TextFace = new Typeface(FontFamily.Parse("Microsoft YaHei UI, PingFang SC, Helvetica Neue, Arial"), FontStyle.Normal, FontWeight.Normal);
        private static readonly Typeface BoldFace = new Typeface(FontFamily.Parse("Microsoft YaHei UI, PingFang SC, Helvetica Neue, Arial"), FontStyle.Normal, FontWeight.Bold);

        private static readonly string[] NoteNames = { "C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B" };
        private static readonly string[] HintByOffset =
        {
            "Z","S","X","D","C","V","G","B","H","N","J","M",
            "Q","2","W","3","E","R","5","T","6","Y","7","U",
            "I","9","O","0","P","[","\\","]"
        };

        private static readonly Dictionary<Key, int> KeyMap = new Dictionary<Key, int>
        {
            { Key.Z, 0 }, { Key.S, 1 }, { Key.X, 2 }, { Key.D, 3 }, { Key.C, 4 },
            { Key.V, 5 }, { Key.G, 6 }, { Key.B, 7 }, { Key.H, 8 }, { Key.N, 9 },
            { Key.J, 10 }, { Key.L, 13 }, { Key.M, 11 },
            { Key.Q, 12 }, { Key.D2, 13 }, { Key.W, 14 }, { Key.D3, 15 }, { Key.E, 16 },
            { Key.R, 17 }, { Key.D5, 18 }, { Key.T, 19 }, { Key.D6, 20 }, { Key.Y, 21 },
            { Key.D7, 22 }, { Key.U, 23 }, { Key.I, 24 }, { Key.D9, 25 }, { Key.O, 26 },
            { Key.D0, 27 }, { Key.P, 28 }
        };

        private static readonly Dictionary<string, int> SymMap = new Dictionary<string, int>
        {
            { ",", 12 }, { ".", 14 }, { ";", 15 }, { "/", 16 },
            { "[", 29 }, { "\\", 30 }, { "]", 31 }
        };

        public MainWindow()
        {
            Title = "♪ 模拟钢琴 Piano Simulator";
            Width = 1120;
            Height = 600;
            MinWidth = 980;
            MinHeight = 520;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = new SolidColorBrush(Color.FromRgb(22, 22, 27));

            BuildKeyGeometry();
            BuildUi();

            _playTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
            _playTimer.Tick += PlayTimerTick;

            if (!_audio.TryOpen()) SetStatus("⚠ 无法打开音频设备(错误码 " + _audio.DeviceError + ")，静音运行");
            else SetStatus("键盘: Z–M 低音区 · Q–P 高音区 · 空格 延音 · ←/→ 音区");

            UpdateOctLabel();

            var bg = new Thread(() => Synth.PrerenderAll()) { IsBackground = true, Priority = ThreadPriority.BelowNormal };
            bg.Start();

            Deactivated += (s, e) =>
            {
                ReleaseAllManual();
                if (_spaceSustain) { _spaceSustain = false; UpdateSustain(); }
            };
        }

        // ================= UI 构建 =================

        private void BuildUi()
        {
            var root = new Grid { RowDefinitions = new RowDefinitions("46,42,*,26") };

            // ---- Row 0: 标题 + 音色/音量/延音/音区 ----
            var header = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0) };
            header.Children.Add(new TextBlock { Text = "♪ 模拟钢琴", FontSize = 17, FontWeight = FontWeight.Bold, Foreground = FgBrush, VerticalAlignment = VerticalAlignment.Center });
            header.Children.Add(Spacer(24));
            header.Children.Add(Lbl("音色"));
            _cmbTimbre = new ComboBox { Width = 118, FontSize = 13, Focusable = false, VerticalAlignment = VerticalAlignment.Center };
            foreach (var n in Synth.TimbreNames) _cmbTimbre.Items.Add(n);
            _cmbTimbre.SelectedIndex = 0;
            _cmbTimbre.SelectionChanged += (s, e) =>
            {
                int i = _cmbTimbre.SelectedIndex;
                if (i >= 0) { _timbre = i; _audio.ReleaseAll(0.10); _sustainedHeld.Clear(); }
            };
            header.Children.Add(_cmbTimbre);
            header.Children.Add(Spacer(18));
            header.Children.Add(Lbl("音量"));
            _tbVol = new Slider { Minimum = 0, Maximum = 100, Value = 75, Width = 120, Focusable = false, VerticalAlignment = VerticalAlignment.Center };
            _tbVol.PropertyChanged += (s, e) =>
            {
                if (e.Property == Slider.ValueProperty) _audio.SetMaster((float)_tbVol.Value / 100f);
            };
            header.Children.Add(_tbVol);
            header.Children.Add(Spacer(16));
            _btnSustain = Btn("延音 关", 80, () => { _latchSustain = !_latchSustain; UpdateSustain(); PedalCheck(); });
            header.Children.Add(_btnSustain);
            header.Children.Add(Spacer(10));
            _btnOctDn = Btn("◀", 30, () => ShiftOct(-1));
            header.Children.Add(_btnOctDn);
            _lblOct = Lbl("音区");
            _lblOct.MinWidth = 92;
            _lblOct.TextAlignment = TextAlignment.Center;
            header.Children.Add(_lblOct);
            _btnOctUp = Btn("▶", 30, () => ShiftOct(1));
            header.Children.Add(_btnOctUp);
            root.Children.Add(header);

            // ---- Row 1: 录音/示范曲 + 状态 ----
            var toolbar = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0) };
            var left = new StackPanel { Orientation = Orientation.Horizontal };
            _btnRec = Btn("● 录制", 78, BtnRecClick);
            _btnPlayRec = Btn("▶ 回放", 78, () => { if (_recEvents.Count > 0 && !_recording) StartPlayback(FromRec(), "回放录音中…"); });
            _btnClear = Btn("清空", 56, () => { if (!_recording) { _recEvents.Clear(); SetStatus("录音已清空"); } });
            left.Children.Add(_btnRec);
            left.Children.Add(_btnPlayRec);
            left.Children.Add(_btnClear);
            left.Children.Add(Spacer(22));
            left.Children.Add(Lbl("示范曲"));
            _cmbSong = new ComboBox { Width = 108, FontSize = 13, Focusable = false, VerticalAlignment = VerticalAlignment.Center };
            foreach (var sg in Songs.All) _cmbSong.Items.Add(sg.Name);
            _cmbSong.SelectedIndex = 0;
            left.Children.Add(_cmbSong);
            left.Children.Add(Spacer(8));
            _btnPlaySong = Btn("▶ 播放", 70, PlaySong);
            _btnStop = Btn("■ 停止", 66, () => StopPlayback());
            left.Children.Add(_btnPlaySong);
            left.Children.Add(_btnStop);
            Grid.SetColumn(left, 0);
            toolbar.Children.Add(left);

            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _lblStatus = new TextBlock { Text = "", FontSize = 12, Foreground = LblBrush, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 500, TextTrimming = TextTrimming.CharacterEllipsis };
            _lblNote = new TextBlock { Text = "", FontSize = 15, FontWeight = FontWeight.Bold, Foreground = NoteBrush, Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            right.Children.Add(_lblStatus);
            right.Children.Add(_lblNote);
            Grid.SetColumn(right, 2);
            toolbar.Children.Add(right);
            root.Children.Add(toolbar);
            Grid.SetRow(toolbar, 1);

            // ---- Row 2: 琴键 ----
            _piano = new PianoPanel { Owner = this };
            _piano.PointerPressed += (s, e) =>
            {
                var pt = e.GetCurrentPoint(_piano);
                if (!pt.Properties.IsLeftButtonPressed) return;
                _mouseDown = true;
                e.Pointer.Capture(_piano);
                MousePress(pt.Position);
                e.Handled = true;
            };
            _piano.PointerMoved += (s, e) =>
            {
                if (_mouseDown) MousePress(e.GetCurrentPoint(_piano).Position);
            };
            _piano.PointerReleased += (s, e) =>
            {
                e.Pointer.Capture(null);
                PianoMouseRelease();
            };
            _piano.PointerCaptureLost += (s, e) => PianoMouseRelease();
            Grid.SetRow(_piano, 2);
            root.Children.Add(_piano);

            // ---- Row 3: 提示 ----
            var hint = new TextBlock
            {
                Text = "键盘: Z–M 低音区 · Q–P 高音区 · 空格 延音 · ←/→ 音区 · 鼠标按住可滑奏 · 按键越靠下越响",
                FontSize = 11,
                Foreground = LblBrush,
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetRow(hint, 3);
            root.Children.Add(hint);

            Content = root;
        }

        private static Control Spacer(double w) => new Border { Width = w };

        private static TextBlock Lbl(string t)
        {
            return new TextBlock { Text = t, FontSize = 13, Foreground = LblBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        }

        private Button Btn(string text, double width, Action onClick)
        {
            var b = new Button
            {
                Content = text,
                Width = width,
                Height = 28,
                FontSize = 13,
                Foreground = BtnFg,
                Background = BtnBg,
                VerticalAlignment = VerticalAlignment.Center,
                Focusable = false,
                Padding = new Thickness(2, 0)
            };
            b.Click += (s, e) => onClick();
            return b;
        }

        private void SetStatus(string s) { _lblStatus.Text = s; }

        private static string NoteName(int m) => NoteNames[m % 12] + (m / 12 - 1);
        private static string Hint(int offset) => offset >= 0 && offset < HintByOffset.Length ? HintByOffset[offset] : null;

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

        private void RebuildGeometry(Size size)
        {
            _geoW = size.Width;
            _geoH = size.Height;
            _geoShift = _octShift;
            int whites = _whiteMidi.Count;
            double kw = size.Width / whites;
            double H = size.Height;
            _whiteGeos.Clear();
            for (int i = 0; i < whites; i++)
                _whiteGeos.Add(RoundedBottom(new Rect(i * kw + 1, 0, kw - 2, H - 1), 6));
            double bw = kw * 0.62;
            double bh = H * 0.62;
            _blackGeos.Clear();
            foreach (var b in _blackMidi)
            {
                int wi = _whiteIndexOf[b + 1];
                _blackGeos.Add(RoundedBottom(new Rect(wi * kw - bw / 2, 0, bw, bh), 4));
            }
        }

        private static Geometry RoundedBottom(Rect r, double rad)
        {
            double d = rad * 2;
            if (d * 2 > r.Width || d * 2 > r.Height) return new RectangleGeometry(r);
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(new Point(r.Left, r.Top), true);
                c.LineTo(new Point(r.Right, r.Top));
                c.LineTo(new Point(r.Right, r.Bottom - d));
                c.ArcTo(new Point(r.Right - d, r.Bottom), new Size(d, d), 0, false, SweepDirection.Clockwise);
                c.LineTo(new Point(r.Left + d, r.Bottom));
                c.ArcTo(new Point(r.Left, r.Bottom - d), new Size(d, d), 0, false, SweepDirection.Clockwise);
                c.EndFigure(true);
            }
            return g;
        }

        private void DrawCentered(DrawingContext ctx, string s, Typeface face, double size, IBrush brush, double cx, double y)
        {
            var ft = new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, size, brush);
            ctx.DrawText(ft, new Point(cx - ft.Width / 2, y));
        }

        internal void RenderPiano(DrawingContext ctx, Size size)
        {
            ctx.FillRectangle(PanelBg, new Rect(0, 0, size.Width, size.Height));
            int whites = _whiteMidi.Count;
            if (whites == 0 || size.Width < 10 || size.Height < 10) return;
            double kw = size.Width / whites;
            double H = size.Height;
            int baseMidi = BaseMidi + _octShift * 12;

            if (Math.Abs(_geoW - size.Width) > 0.5 || Math.Abs(_geoH - size.Height) > 0.5 || _geoShift != _octShift)
                RebuildGeometry(size);

            for (int i = 0; i < whites; i++)
            {
                int m = _whiteMidi[i];
                bool active = _hlMouse.Contains(m) || _hlKeys.Contains(m) || _hlPlay.Contains(m);
                ctx.DrawGeometry(active ? WhiteActive : WhiteIdle, KeyPen, _whiteGeos[i]);
                double cx = i * kw + kw / 2;
                string hint = Hint(m - baseMidi);
                if (hint != null)
                    DrawCentered(ctx, hint, BoldFace, 12, active ? HintActive : HintIdle, cx, H - 46);
                DrawCentered(ctx, NoteName(m), TextFace, 11, active ? HintActive : NoteLabelIdle, cx, H - 26);
            }

            double bw = kw * 0.62;
            double bh = H * 0.62;
            for (int i = 0; i < _blackMidi.Count; i++)
            {
                int b = _blackMidi[i];
                bool active = _hlMouse.Contains(b) || _hlKeys.Contains(b) || _hlPlay.Contains(b);
                ctx.DrawGeometry(active ? BlackActive : BlackIdle, BlackPen, _blackGeos[i]);
                string hint = Hint(b - baseMidi);
                if (hint != null)
                {
                    double cx = _whiteIndexOf[b + 1] * kw;
                    DrawCentered(ctx, hint, BoldFace, 10, active ? BlackHintActive : BlackHintIdle, cx, bh - 20);
                }
            }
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
                _piano.InvalidateVisual();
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
            _piano.InvalidateVisual();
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
            _piano.InvalidateVisual();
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
            _piano.InvalidateVisual();
        }

        private void UpdateSustain()
        {
            bool on = _latchSustain || _spaceSustain;
            _btnSustain.Content = on ? "延音 开" : "延音 关";
            _btnSustain.Background = on ? AccentBg : BtnBg;
        }

        // ================= 鼠标 =================

        private void MousePress(Point p)
        {
            int midi = HitTest(p.X, p.Y);
            if (midi != _mouseKey)
            {
                if (_mouseKey >= 0) ReleaseNote(_mouseKey, false);
                _mouseKey = midi;
                if (midi >= 0)
                {
                    var size = _piano.Bounds.Size;
                    double f = Math.Min(1.0, p.Y / (size.Height * 0.62));
                    PressNote(midi, 0.55 + 0.42 * f, false);
                }
            }
        }

        private void PianoMouseRelease()
        {
            if (_mouseKey >= 0) { ReleaseNote(_mouseKey, false); _mouseKey = -1; }
            _mouseDown = false;
        }

        private int HitTest(double x, double y)
        {
            var size = _piano.Bounds.Size;
            int whites = _whiteMidi.Count;
            if (whites == 0 || size.Width <= 0) return -1;
            double kw = size.Width / whites;
            double blackH = size.Height * 0.62;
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

        // ================= 键盘 =================

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Key == Key.Space)
            {
                if (!_spaceSustain) { _spaceSustain = true; UpdateSustain(); }
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Left) { ShiftOct(-1); e.Handled = true; return; }
            if (e.Key == Key.Right) { ShiftOct(1); e.Handled = true; return; }

            int off;
            string idK = "K:" + e.Key;
            if (KeyMap.TryGetValue(e.Key, out off))
            {
                if (!_keyDownMidi.ContainsKey(idK))
                {
                    int midi = BaseMidi + _octShift * 12 + off;
                    _keyDownMidi[idK] = midi;
                    PressNote(midi, 0.92, true);
                }
                e.Handled = true;
                return;
            }
            string sym = e.KeySymbol;
            if (!string.IsNullOrEmpty(sym) && SymMap.TryGetValue(sym, out off))
            {
                string idS = "S:" + sym;
                if (!_keyDownMidi.ContainsKey(idS))
                {
                    int midi = BaseMidi + _octShift * 12 + off;
                    _keyDownMidi[idS] = midi;
                    PressNote(midi, 0.92, true);
                }
                e.Handled = true;
            }
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            base.OnKeyUp(e);
            if (e.Key == Key.Space)
            {
                _spaceSustain = false;
                UpdateSustain();
                PedalCheck();
                e.Handled = true;
                return;
            }
            string idK = "K:" + e.Key;
            string idS = "S:" + (e.KeySymbol ?? "");
            int midi;
            string hit = null;
            if (_keyDownMidi.TryGetValue(idK, out midi)) hit = idK;
            else if (_keyDownMidi.TryGetValue(idS, out midi)) hit = idS;
            if (hit != null)
            {
                _keyDownMidi.Remove(idK);
                _keyDownMidi.Remove(idS);
                ReleaseNote(midi, true);
                e.Handled = true;
            }
        }

        protected override void OnClosed(EventArgs e)
        {
            StopPlayback();
            _audio.ReleaseAll(0.05);
            _audio.Dispose();
            base.OnClosed(e);
        }

        // ================= 录音 / 播放 =================

        private void BtnRecClick()
        {
            if (!_recording)
            {
                _recEvents.Clear();
                _recOpen.Clear();
                _recording = true;
                _recSw.Restart();
                _btnRec.Content = "■ 停止";
                _btnRec.Background = RecBg;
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
            _btnRec.Content = "● 录制";
            _btnRec.Background = BtnBg;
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
            if (_playTimer != null && _playTimer.IsEnabled) _playTimer.Stop();
            _playlist = null;
            _audio.ReleaseAll(0.08);
            if (_hlPlay.Count > 0) { _hlPlay.Clear(); _piano.InvalidateVisual(); }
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
            if (dirty) _piano.InvalidateVisual();
            if (t > _playlistEnd + 350) StopPlayback();
        }
    }

    internal sealed class PianoPanel : Control
    {
        public MainWindow Owner;
        public override void Render(DrawingContext context) => Owner?.RenderPiano(context, Bounds.Size);
    }
}
