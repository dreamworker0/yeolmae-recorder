using System.Drawing.Drawing2D;

namespace YeolmaeRecorder.App;

/// <summary>마이크 입력 크기 막대. -60dB~0dB를 0~100%로 보여 준다.</summary>
public sealed class LevelMeter : Control
{
    private float _db = -90, _hold = -90;
    private DateTime _holdAt;

    public LevelMeter()
    {
        DoubleBuffered = true;
        Height = 26;
        SetStyle(ControlStyles.ResizeRedraw, true);
    }

    /// <summary>0~1 선형 피크를 넣는다(100ms마다).</summary>
    public void Push(float peak)
    {
        float db = peak <= 0.00001f ? -90 : 20 * MathF.Log10(peak);
        _db = db > _db ? db : MathF.Max(db, _db - 3f); // 천천히 내려감
        if (_db >= _hold || DateTime.UtcNow - _holdAt > TimeSpan.FromSeconds(1.5))
        {
            _hold = _db;
            _holdAt = DateTime.UtcNow;
        }
        Invalidate();
    }

    public void Reset()
    {
        _db = _hold = -90;
        Invalidate();
    }

    private static float Frac(float db) => Math.Clamp((db + 60f) / 60f, 0f, 1f);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var r = ClientRectangle;
        g.Clear(Color.FromArgb(40, 40, 40));
        int w = (int)(r.Width * Frac(_db));
        if (w > 0)
        {
            using var br = new LinearGradientBrush(r, Color.LimeGreen, Color.Red, LinearGradientMode.Horizontal);
            var blend = new ColorBlend
            {
                Colors = new[] { Color.LimeGreen, Color.LimeGreen, Color.Gold, Color.Red },
                Positions = new[] { 0f, Frac(-18), Frac(-6), 1f },
            };
            br.InterpolationColors = blend;
            g.FillRectangle(br, 0, 0, w, r.Height);
        }
        int hx = (int)(r.Width * Frac(_hold));
        if (hx > 1) g.FillRectangle(Brushes.White, hx - 2, 0, 2, r.Height);

        // 눈금: -40, -20, -10 dB
        using var pen = new Pen(Color.FromArgb(90, 255, 255, 255));
        foreach (var db in new[] { -40f, -20f, -10f })
        {
            int x = (int)(r.Width * Frac(db));
            g.DrawLine(pen, x, 0, x, r.Height);
        }
    }
}

/// <summary>앱 아이콘(잎 달린 열매 + 마이크): 창 제목 표시줄·작업 표시줄용. exe 안의 app.ico를 읽는다.</summary>
public static class AppIcon
{
    private static Icon? _icon;

    public static Icon Get()
    {
        if (_icon != null) return _icon;
        try
        {
            using var s = typeof(AppIcon).Assembly.GetManifestResourceStream("YeolmaeRecorder.app.ico");
            if (s != null) return _icon = new Icon(s);
        }
        catch { /* 아래 기본 아이콘으로 */ }
        return _icon = TrayIcons.Get(false, false);
    }
}

/// <summary>트레이 아이콘: 회색(대기)·빨강(녹음 중), 노란 점 = 수업표 오래됨/주의.</summary>
public static class TrayIcons
{
    private static readonly Dictionary<(bool rec, bool warn, bool paused), Icon> Cache = new();

    /// <summary>회색 = 대기, 빨강 = 녹음 중, 주황 = 일시 정지 중</summary>
    public static Icon Get(bool recording, bool warn, bool paused = false)
    {
        if (Cache.TryGetValue((recording, warn, paused), out var icon)) return icon;
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            var fill = paused ? Color.FromArgb(235, 150, 20) : recording ? Color.FromArgb(220, 30, 30) : Color.FromArgb(70, 90, 110);
            using var bg = new SolidBrush(fill);
            g.FillEllipse(bg, 1, 1, 30, 30);
            // 마이크 모양
            using var white = new SolidBrush(Color.White);
            using var pen = new Pen(Color.White, 2.2f);
            using var path = new GraphicsPath();
            path.AddArc(12, 6, 8, 8, 180, 180);
            path.AddArc(12, 12, 8, 8, 0, 180);
            path.CloseFigure();
            g.FillPath(white, path);
            g.DrawArc(pen, 9, 10, 14, 12, 0, 180);
            g.DrawLine(pen, 16, 22, 16, 26);
            g.DrawLine(pen, 12, 26, 20, 26);
            if (warn)
            {
                g.FillEllipse(Brushes.Gold, 19, 0, 13, 13);
                g.DrawEllipse(Pens.Black, 19, 0, 12, 12);
            }
        }
        icon = Icon.FromHandle(bmp.GetHicon());
        Cache[(recording, warn, paused)] = icon;
        return icon;
    }
}

/// <summary>
/// 흘러가는 파형: 최근 몇 초의 마이크 소리를 가운데 기준 위아래 막대로 그린다(오른쪽이 지금).
/// 녹음 중 = 산호빛 빨강, 일시 정지 = 호박색(멈춘 채로), 대기 = 가는 점선.
/// </summary>
public sealed class WaveformView : Control
{
    public enum Mode { Idle, Recording, Paused }

    private readonly float[] _hist = new float[600];
    private int _head, _count;
    private float _lastDb = -90;
    private Mode _mode = Mode.Idle;

    public WaveformView()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Height = 96;
    }

    public Mode State
    {
        get => _mode;
        set { if (_mode != value) { _mode = value; Invalidate(); } }
    }

    /// <summary>막대 높이의 아래 끝(dBFS). −70~0dB를 높이 0~1로 고르게(dB 그대로) 나눈다.</summary>
    private const float MinDb = -70f;

    /// <summary>눈금선을 긋는 dB 값</summary>
    private static readonly float[] Ticks = { -60f, -40f, -20f };

    private static float Frac(float db) => Math.Clamp((db - MinDb) / -MinDb, 0f, 1f);

    /// <summary>선형 피크(1 = 0dBFS, 약 50ms마다).</summary>
    public void Push(float peak)
    {
        _lastDb = peak <= 0.0000001f ? -140 : 20 * MathF.Log10(peak);
        // 작은 소리도 보이게: 예전(−54dB부터, 작은 값은 더 눌러 그림) 대신 −70dB부터 dB 그대로
        float v = Frac(_lastDb);
        _hist[_head] = v;
        _head = (_head + 1) % _hist.Length;
        _count = Math.Min(_count + 1, _hist.Length);
        Invalidate();
    }

    public void Clear()
    {
        _count = 0;
        _lastDb = -90;
        Invalidate();
    }

    private static GraphicsPath Rounded(RectangleF r, float rad)
    {
        var p = new GraphicsPath();
        float d = rad * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? SystemColors.Control);

        var box = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        float radius = LogicalToDeviceUnits(10);
        using (var path = Rounded(box, radius))
        using (var bg = new LinearGradientBrush(box, Color.FromArgb(28, 31, 40), Color.FromArgb(18, 20, 26), LinearGradientMode.Vertical))
        {
            g.FillPath(bg, path);
            using var edge = new Pen(Color.FromArgb(55, 255, 255, 255), 1f);
            g.DrawPath(edge, path);
        }

        float pad = LogicalToDeviceUnits(10);
        float gutter = LogicalToDeviceUnits(24); // 왼쪽 dB 눈금 숫자 자리
        float left = pad + gutter, right = Width - pad - LogicalToDeviceUnits(54); // 오른쪽은 dB 숫자 자리
        float mid = Height / 2f;
        float half = Height / 2f - LogicalToDeviceUnits(9);

        // 가운데 기준선
        using (var center = new Pen(Color.FromArgb(40, 255, 255, 255), 1f) { DashStyle = DashStyle.Dot })
            g.DrawLine(center, left, mid, right, mid);

        // dB 눈금: 가운데에서 위아래로 같은 거리에 선을 긋고, 숫자는 위쪽에만 적는다(위에서부터 −20, −40, −60).
        if (_mode != Mode.Idle)
        {
            using var tickPen = new Pen(Color.FromArgb(28, 255, 255, 255), 1f) { DashStyle = DashStyle.Dash };
            using var tickFont = new Font("맑은 고딕", 6.5f);
            using var tickBrush = new SolidBrush(Color.FromArgb(120, 200, 205, 215));
            foreach (var t in Ticks)
            {
                float y = Frac(t) * half;
                g.DrawLine(tickPen, left, mid - y, right, mid - y);
                g.DrawLine(tickPen, left, mid + y, right, mid + y);
                string label = $"{t:0}";
                var ts = g.MeasureString(label, tickFont);
                float ly = mid - y - ts.Height / 2;
                g.DrawString(label, tickFont, tickBrush, left - ts.Width - 2, ly);
            }
        }

        Color accent = _mode switch
        {
            Mode.Recording => Color.FromArgb(255, 92, 102),
            Mode.Paused => Color.FromArgb(255, 186, 72),
            _ => Color.FromArgb(120, 130, 150),
        };

        float barW = Math.Max(2f, LogicalToDeviceUnits(3));
        float gap = Math.Max(1.5f, LogicalToDeviceUnits(2));
        float step = barW + gap;
        int n = (int)((right - left) / step);

        if (_mode != Mode.Idle)
        {
            for (int i = 0; i < n && i < _count; i++)
            {
                int idx = (_head - 1 - i + _hist.Length) % _hist.Length;
                float v = _hist[idx];
                float h = Math.Max(barW, v * half * 2);
                float x = right - (i + 1) * step;
                float age = (float)i / n; // 0 = 지금, 1 = 가장 오래됨
                int alpha = (int)(255 * (1f - 0.75f * age));
                if (_mode == Mode.Paused) alpha = (int)(alpha * 0.55f);

                // 큰 소리(거의 넘침)는 끝을 밝게
                var c1 = v > 0.92f ? Color.FromArgb(alpha, 255, 236, 200) : Color.FromArgb(alpha, accent);
                var c2 = Color.FromArgb((int)(alpha * 0.55f), accent);
                var r = new RectangleF(x, mid - h / 2, barW, h);
                using var br = new LinearGradientBrush(new RectangleF(x, mid - half - 1, barW, half * 2 + 2), c1, c2, LinearGradientMode.Vertical)
                {
                    InterpolationColors = new ColorBlend { Colors = new[] { c2, c1, c2 }, Positions = new[] { 0f, 0.5f, 1f } },
                };
                using var bp = Rounded(r, barW / 2);
                g.FillPath(br, bp);
            }

            // 지금 위치 점(은은하게 빛남)
            if (_mode == Mode.Recording && _count > 0)
            {
                float dot = LogicalToDeviceUnits(4);
                using var glow = new SolidBrush(Color.FromArgb(70, accent));
                g.FillEllipse(glow, right + gap - dot, mid - dot, dot * 2, dot * 2);
                using var core = new SolidBrush(Color.FromArgb(255, 255, 220, 220));
                g.FillEllipse(core, right + gap - dot / 2, mid - dot / 2, dot, dot);
            }
        }

        // 오른쪽 dB 숫자 / 상태 글자
        using var small = new Font("맑은 고딕", 8.5f);
        using var dim = new SolidBrush(Color.FromArgb(150, 220, 225, 235));
        string db = _mode == Mode.Recording ? (_lastDb <= -139 ? "−∞ dB" : _lastDb > 0 ? $"+{_lastDb:0} dB" : $"{_lastDb:0} dB") : "";
        var sz = g.MeasureString(db, small);
        g.DrawString(db, small, dim, Width - pad - sz.Width, mid - sz.Height / 2);

        string? overlay = _mode switch
        {
            Mode.Paused => "⏸  일시 정지 중 — 이 동안은 녹음되지 않습니다",
            Mode.Idle => "대기 중 — 수업을 두 번 누르면 녹음을 시작합니다",
            _ => null,
        };
        if (overlay != null)
        {
            using var f = new Font("맑은 고딕", 10f, _mode == Mode.Paused ? FontStyle.Bold : FontStyle.Regular);
            using var b = new SolidBrush(_mode == Mode.Paused ? Color.FromArgb(255, 214, 140) : Color.FromArgb(150, 200, 205, 215));
            var s = g.MeasureString(overlay, f);
            float ox = (left + right - s.Width) / 2, oy = mid - s.Height / 2;
            // 가운데 점선이 글자를 가로지르지 않게 글자 뒤에 바탕을 깐다
            {
                using var plate = new SolidBrush(Color.FromArgb(200, 24, 26, 32));
                using var pp = Rounded(new RectangleF(ox - 10, oy - 4, s.Width + 20, s.Height + 8), 8);
                g.FillPath(plate, pp);
            }
            g.DrawString(overlay, f, b, ox, oy);
        }
    }
}
