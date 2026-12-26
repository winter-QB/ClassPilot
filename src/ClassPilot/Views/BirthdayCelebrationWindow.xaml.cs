using System.IO;
using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using ClassPilot.Core.Community;

namespace ClassPilot.Views;

/// <summary>
/// v1.16 午间生日庆祝窗口：全屏/置顶、不抢焦点（ShowActivated=False）；点击任意位置、Esc 或到点自动关闭。
/// 蓝底白字 + 气球/彩带/星星适度动画；可选轻柔提示音（默认开、音量很低，不朗读、不改系统音量）。
/// 只展示当天过生日的学生与老师，与宠物无关。
/// </summary>
public partial class BirthdayCelebrationWindow : Window
{
    private const int MaxParticles = 90;

    private readonly IReadOnlyList<BirthdayPerson> _people;
    private readonly int _durationSeconds;
    private readonly bool _soundEnabled;
    private readonly Random _rng = new();
    private readonly List<Particle> _particles = new();
    private readonly List<StarItem> _stars = new();
    private readonly DispatcherTimer _animTimer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly DispatcherTimer _autoTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private DateTime _startedAt;
    private DateTime _closeAt;
    private bool _started;
    private bool _closing;
    private static SoundPlayer? _chimePlayer;
    private static MemoryStream? _chimeStream;

    public BirthdayCelebrationWindow()
        : this(Array.Empty<BirthdayPerson>(), 20, false)
    {
    }

    public BirthdayCelebrationWindow(IReadOnlyList<BirthdayPerson> people, int durationSeconds = 20, bool soundEnabled = true)
    {
        InitializeComponent();
        _people = people ?? Array.Empty<BirthdayPerson>();
        _durationSeconds = Math.Clamp(durationSeconds, 5, 120);
        _soundEnabled = soundEnabled;
        // WPF 不允许 ShowActivated=False 与 WindowState=Maximized 同时使用：
        // 这里改为普通窗口 + 手动铺满主屏（WindowStyle=None、Topmost=True，仍覆盖任务栏）。
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = 0;
        Top = 0;
        Width = SystemParameters.PrimaryScreenWidth;
        Height = SystemParameters.PrimaryScreenHeight;
        Loaded += OnLoaded;
        Closing += OnClosing;
        _animTimer.Tick += OnAnimTick;
        _autoTimer.Tick += OnAutoTick;
    }

    /// <summary>展示时长（秒，实际生效值）。</summary>
    public int DurationSeconds => _durationSeconds;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_started) return;
        _started = true;
        _startedAt = DateTime.Now;
        _closeAt = _startedAt.AddSeconds(_durationSeconds);

        var names = _people.Select(p => p.Name).Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
        NamesText.Text = names.Count > 0
            ? string.Join("、", names)
            : "亲爱的同学";
        RoleText.Text = string.Join("   ·   ", _people.Select(p =>
        {
            var role = p.IsTeacher ? (string.IsNullOrWhiteSpace(p.Role) ? "老师" : p.Role) : "学生";
            var detail = p.IsTeacher ? p.Detail : "";
            return string.IsNullOrWhiteSpace(detail) ? $"{p.Name}（{role}）" : $"{p.Name}（{role} · {detail}）";
        }));
        RoleText.Visibility = string.IsNullOrWhiteSpace(RoleText.Text) ? Visibility.Collapsed : Visibility.Visible;
        var plural = _people.Count > 1;
        WishText.Text = plural
            ? "愿今天的你们，被好运和欢笑包围，每一岁都奔走在自己的热爱里。"
            : "愿今天的你，被好运和欢笑包围，每一岁都奔走在自己的热爱里。";
        SubText.Text = "把最热烈的掌声送给今天的寿星，也把最甜的祝福留给彼此。";

        BuildDecor();
        _animTimer.Start();
        _autoTimer.Start();
        try
        {
            InputManager.Current.PreProcessInput += OnPreProcessInput;
        }
        catch { /* 忽略：点击/自动关闭仍可用 */ }
        if (_soundEnabled) PlayGentleChime();
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _animTimer.Stop();
        _autoTimer.Stop();
        try { InputManager.Current.PreProcessInput -= OnPreProcessInput; } catch { /* 退出时忽略 */ }
    }

    private void OnRootMouseDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        CloseSafely();
    }

    private void OnPreProcessInput(object? sender, PreProcessInputEventArgs e)
    {
        // 本窗口不抢焦点：通过应用级输入预处理捕获 Esc（无论焦点在课表窗还是其它辅助窗口）
        if (_closing) return;
        if (e.StagingItem?.Input is not KeyEventArgs ke) return;
        if (ke.RoutedEvent != Keyboard.PreviewKeyDownEvent || ke.Key != Key.Escape) return;
        ke.Handled = true;
        CloseSafely();
    }

    private void OnAutoTick(object? sender, EventArgs e)
    {
        if (_closing) return;
        if (DateTime.Now >= _closeAt) CloseSafely();
    }

    private void CloseSafely()
    {
        if (_closing) return;
        _closing = true;
        try { Close(); } catch { /* 忽略 */ }
    }

    // =========================================================================
    // 装饰与动画（适度：彩带缓缓飘落、气球轻轻上浮、星星闪烁）
    // =========================================================================

    private void BuildDecor()
    {
        DecorCanvas.Children.Clear();
        _particles.Clear();
        _stars.Clear();
        var w = Math.Max(ActualWidth, SystemParameters.PrimaryScreenWidth);
        var h = Math.Max(ActualHeight, SystemParameters.PrimaryScreenHeight);
        _screenW = w;
        _screenH = h;

        // 星星：散落在上半屏与边角，若隐若现地闪烁
        var starCount = 16;
        for (var i = 0; i < starCount; i++)
        {
            var size = 12 + _rng.NextDouble() * 20;
            var star = CreateStar(size, Color.FromRgb(0xFF, 0xF3, 0xB0));
            star.Opacity = 0.25 + _rng.NextDouble() * 0.45;
            var x = _rng.NextDouble() * w;
            var y = _rng.NextDouble() * h * 0.55 + (i % 3 == 0 ? h * 0.35 : 0);
            Canvas.SetLeft(star, x);
            Canvas.SetTop(star, y);
            DecorCanvas.Children.Add(star);
            _stars.Add(new StarItem(star, 0.28 + _rng.NextDouble() * 0.4, _rng.NextDouble() * Math.PI * 2, 1.2 + _rng.NextDouble() * 1.6));
        }

        // 气球：从屏幕底部缓缓上浮（8 个）
        var balloonColors = new[]
        {
            Color.FromRgb(0xFF, 0xD1, 0x66), Color.FromRgb(0xFF, 0x8A, 0x9C), Color.FromRgb(0x8E, 0xD8, 0xFF),
            Color.FromRgb(0xB9, 0xF6, 0xCA), Color.FromRgb(0xFF, 0xF0, 0x9A), Color.FromRgb(0xD7, 0xB4, 0xFF),
            Color.FromRgb(0xFF, 0xB7, 0x8A), Color.FromRgb(0xA7, 0xF3, 0xE8)
        };
        for (var i = 0; i < balloonColors.Length; i++)
        {
            var bw = 58 + _rng.NextDouble() * 34;
            var bh = bw * 1.2;
            var balloon = new Ellipse
            {
                Width = bw,
                Height = bh,
                Fill = new SolidColorBrush(balloonColors[i % balloonColors.Length]),
                Opacity = 0.70
            };
            var x = (i + 0.5) / balloonColors.Length * w + (_rng.NextDouble() - 0.5) * 120 - bw / 2;
            var y = h + 40 + _rng.NextDouble() * h * 0.9;
            Canvas.SetLeft(balloon, x);
            Canvas.SetTop(balloon, y);
            DecorCanvas.Children.Add(balloon);
            _particles.Add(new Particle
            {
                Shape = balloon,
                Kind = ParticleKind.Balloon,
                X = x,
                Y = y,
                SpeedY = -(18 + _rng.NextDouble() * 26),
                Drift = 14 + _rng.NextDouble() * 22,
                Phase = _rng.NextDouble() * Math.PI * 2,
                Spin = 0,
                Rotate = 0
            });
        }

        // 彩带：从顶部缓缓飘落（约 56 片）
        var confettiColors = new[]
        {
            Color.FromRgb(0xFF, 0xD5, 0x4F), Color.FromRgb(0xFF, 0x8A, 0x80), Color.FromRgb(0x80, 0xD8, 0xFF),
            Color.FromRgb(0xB9, 0xF6, 0xCA), Color.FromRgb(0xFF, 0xFF, 0xFF), Color.FromRgb(0xFF, 0x80, 0xAB),
            Color.FromRgb(0xFF, 0xE0, 0x82), Color.FromRgb(0xC5, 0xCA, 0xE9)
        };
        var confettiCount = Math.Min(56, MaxParticles - _particles.Count);
        for (var i = 0; i < confettiCount; i++)
        {
            var cw = 9 + _rng.NextDouble() * 10;
            var ch = 5 + _rng.NextDouble() * 8;
            var piece = new Rectangle
            {
                Width = cw,
                Height = ch,
                RadiusX = 1.5,
                RadiusY = 1.5,
                Fill = new SolidColorBrush(confettiColors[i % confettiColors.Length]),
                Opacity = 0.55 + _rng.NextDouble() * 0.35
            };
            piece.RenderTransformOrigin = new Point(0.5, 0.5);
            piece.RenderTransform = new RotateTransform(_rng.NextDouble() * 360);
            var x = _rng.NextDouble() * w;
            var y = -20 - _rng.NextDouble() * h;
            Canvas.SetLeft(piece, x);
            Canvas.SetTop(piece, y);
            DecorCanvas.Children.Add(piece);
            _particles.Add(new Particle
            {
                Shape = piece,
                Kind = ParticleKind.Confetti,
                X = x,
                Y = y,
                SpeedY = 38 + _rng.NextDouble() * 55,
                Drift = 18 + _rng.NextDouble() * 32,
                Phase = _rng.NextDouble() * Math.PI * 2,
                Spin = (_rng.NextDouble() < 0.5 ? -1 : 1) * (40 + _rng.NextDouble() * 110),
                Rotate = _rng.NextDouble() * 360
            });
        }
    }

    private double _screenW;
    private double _screenH;

    private static Polygon CreateStar(double size, Color color)
    {
        var points = new PointCollection();
        var outer = size / 2;
        var inner = outer * 0.45;
        for (var i = 0; i < 10; i++)
        {
            var radius = i % 2 == 0 ? outer : inner;
            var angle = -Math.PI / 2 + i * Math.PI / 5;
            points.Add(new Point(outer + radius * Math.Cos(angle), outer + radius * Math.Sin(angle)));
        }
        var star = new Polygon { Points = points, Fill = new SolidColorBrush(color), Width = size, Height = size };
        star.RenderTransformOrigin = new Point(0.5, 0.5);
        star.RenderTransform = new ScaleTransform(1, 1);
        return star;
    }

    private void OnAnimTick(object? sender, EventArgs e)
    {
        if (_closing) return;
        var t = (DateTime.Now - _startedAt).TotalSeconds;
        var w = _screenW > 0 ? _screenW : Math.Max(ActualWidth, 1);
        var h = _screenH > 0 ? _screenH : Math.Max(ActualHeight, 1);
        var dt = 0.033;

        foreach (var p in _particles)
        {
            p.Phase += dt * 0.8;
            p.Y += p.SpeedY * dt;
            p.Rotate += p.Spin * dt;
            var sway = Math.Sin(p.Phase) * p.Drift;
            var x = p.X + sway;
            if (p.Kind == ParticleKind.Confetti)
            {
                if (p.Y > h + 24)
                {
                    p.Y = -24;
                    p.X = _rng.NextDouble() * w;
                }
                if (x < -30) x = -30;
                if (x > w + 30) x = w + 30;
            }
            else
            {
                if (p.Y < -p.Shape.Height - 40)
                {
                    p.Y = h + 40 + _rng.NextDouble() * 100;
                    p.X = _rng.NextDouble() * Math.Max(1, w - p.Shape.Width);
                }
                if (x < -60) x = -60;
                if (x > w + 60) x = w + 60;
            }
            Canvas.SetLeft(p.Shape, x);
            Canvas.SetTop(p.Shape, p.Y);
            if (p.Shape.RenderTransform is RotateTransform rt) rt.Angle = p.Rotate;
        }

        foreach (var s in _stars)
        {
            var o = s.BaseOpacity * (0.55 + 0.45 * Math.Sin(t * s.Speed + s.Phase));
            s.Shape.Opacity = Math.Clamp(o, 0.08, 0.9);
            if (s.Shape.RenderTransform is ScaleTransform st)
            {
                var scale = 0.88 + 0.12 * Math.Sin(t * s.Speed * 0.7 + s.Phase);
                st.ScaleX = scale;
                st.ScaleY = scale;
            }
        }
    }

    // =========================================================================
    // 轻柔提示音（程序内实时合成，约 1.1 秒、两个柔和音符、低音量；不朗读/不改系统音量）
    // =========================================================================

    private static void PlayGentleChime()
    {
        try
        {
            const int sampleRate = 44100;
            const double seconds = 1.15;
            var count = (int)(sampleRate * seconds);
            var data = new short[count];
            // 两个柔和音符：E6（1318.5Hz）在前，G6（1568Hz）稍后叠入；指数衰减 + 短淡入
            for (var i = 0; i < count; i++)
            {
                var t = (double)i / sampleRate;
                double v = 0;
                var n1 = Note(t, 0.0, 1318.5, 0.16, 0.20);
                var n2 = Note(t, 0.22, 1568.0, 0.14, 0.24);
                v = n1 + n2;
                // 尾部 80ms 淡出，避免爆音
                var tail = (seconds - t) / 0.08;
                if (tail < 1) v *= Math.Max(0, tail);
                v = Math.Clamp(v, -0.32, 0.32);
                data[i] = (short)(v * short.MaxValue);
            }
            var ms = new MemoryStream();
            using (var bw = new BinaryWriter(ms, System.Text.Encoding.ASCII, leaveOpen: true))
            {
                bw.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
                bw.Write(36 + data.Length * 2);
                bw.Write(System.Text.Encoding.ASCII.GetBytes("WAVE"));
                bw.Write(System.Text.Encoding.ASCII.GetBytes("fmt "));
                bw.Write(16);
                bw.Write((short)1);
                bw.Write((short)1);
                bw.Write(sampleRate);
                bw.Write(sampleRate * 2);
                bw.Write((short)2);
                bw.Write((short)16);
                bw.Write(System.Text.Encoding.ASCII.GetBytes("data"));
                bw.Write(data.Length * 2);
                foreach (var s in data) bw.Write(s);
            }
            ms.Position = 0;
            var player = new SoundPlayer(ms);
            _chimePlayer = player; // 保持引用，避免播放中被回收
            _chimeStream = ms;
            player.Play();
        }
        catch
        {
            // 音效失败静默忽略，绝不影响庆祝显示
        }
    }

    private static double Note(double t, double start, double freq, double amplitude, double decay)
    {
        if (t < start) return 0;
        var local = t - start;
        var attack = Math.Min(1.0, local / 0.025);
        var env = attack * Math.Exp(-local / decay);
        // 基频 + 少量泛音，听感更柔和
        return amplitude * env * (Math.Sin(2 * Math.PI * freq * local) + 0.25 * Math.Sin(2 * Math.PI * freq * 2 * local));
    }

    private enum ParticleKind { Balloon, Confetti }

    private sealed class Particle
    {
        public Shape Shape { get; init; } = null!;
        public ParticleKind Kind { get; init; }
        public double X { get; set; }
        public double Y { get; set; }
        public double SpeedY { get; init; }
        public double Drift { get; init; }
        public double Phase { get; set; }
        public double Spin { get; init; }
        public double Rotate { get; set; }
    }

    private sealed class StarItem
    {
        public StarItem(Shape shape, double baseOpacity, double phase, double speed)
        {
            Shape = shape;
            BaseOpacity = baseOpacity;
            Phase = phase;
            Speed = speed;
        }

        public Shape Shape { get; }
        public double BaseOpacity { get; }
        public double Phase { get; }
        public double Speed { get; }
    }
}
