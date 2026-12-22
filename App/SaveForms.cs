using System.Drawing.Drawing2D;
using System.Media;
using YeolmaeRecorder.Core;

namespace YeolmaeRecorder.App;

public enum StopChoice { KeepRecording, StopAndUpload, StopKeepLocal }

/// <summary>「녹음 정지」를 누르면 뜨는 창: 올리기 / 노트북에만 저장 / 계속 녹음.</summary>
public sealed class StopDialog : Form
{
    public StopChoice Choice { get; private set; } = StopChoice.KeepRecording;

    public StopDialog(string label, TimeSpan elapsed, bool testMode)
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "열매똑똑 녹음 — 녹음 정지";
        Font = new Font("맑은 고딕", 11f);
        Icon = AppIcon.Get();
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(18);

        var panel = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Location = new Point(14, 12) };
        panel.Controls.Add(new Label
        {
            Text = $"녹음을 정지할까요?\n{label} · 녹음 {(int)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}",
            AutoSize = true, MaximumSize = new Size(560, 0), Font = new Font("맑은 고딕", 11f, FontStyle.Bold), Margin = new Padding(3, 3, 3, 12),
        });

        Button Big(string text, Color back, Color fore, StopChoice c)
        {
            var b = new Button
            {
                Text = text, Padding = new Padding(14, 0, 14, 0), Margin = new Padding(3, 4, 3, 4),
                Font = new Font("맑은 고딕", 13f, FontStyle.Bold), BackColor = back, ForeColor = fore,
                FlatStyle = FlatStyle.Flat, AutoSize = false, Size = new Size(560, 56), TextAlign = ContentAlignment.MiddleLeft,
            };
            b.FlatAppearance.BorderSize = 0;
            b.Click += (_, _) => { Choice = c; DialogResult = DialogResult.OK; Close(); };
            return b;
        }

        var upload = Big(testMode ? "☁  정지하고 저장 (시험 모드: 올리지 않음)" : "☁  정지하고 구글 드라이브에 올리기",
            Color.FromArgb(26, 115, 232), Color.White, StopChoice.StopAndUpload);
        panel.Controls.Add(upload);
        panel.Controls.Add(Big("💻  정지만 — 노트북에만 저장 (올리지 않음)", Color.FromArgb(235, 236, 240), Color.Black, StopChoice.StopKeepLocal));
        panel.Controls.Add(new Label
        {
            Text = "올리지 않은 녹음은 노트북에 남고, 나중에 창의 「드라이브에 올리기」로 올릴 수 있습니다.",
            AutoSize = true, MaximumSize = new Size(560, 0), ForeColor = Color.DimGray, Margin = new Padding(3, 2, 3, 10),
        });
        var keep = new Button { Text = "계속 녹음", AutoSize = true, Padding = new Padding(10, 4, 10, 4) };
        keep.Click += (_, _) => { Choice = StopChoice.KeepRecording; DialogResult = DialogResult.Cancel; Close(); };
        panel.Controls.Add(keep);

        Controls.Add(panel);
        ResumeLayout(true);
        CancelButton = keep; // Esc = 계속 녹음
        Shown += (_, _) => { Activate(); keep.Focus(); };
    }
}

/// <summary>둥근 막대 하나: 이름, 채워진 정도, 퍼센트.</summary>
public sealed class StepBar : Control
{
    private double _value;
    private string _right = "";
    public Color Accent { get; set; } = Color.FromArgb(26, 115, 232);
    public bool Muted { get; set; }

    private readonly System.Windows.Forms.Timer _anim = new() { Interval = 40 };
    private float _phase;

    /// <summary>얼마나 됐는지 모르는 일: 가득 차지 않고 조각이 왔다 갔다 한다.</summary>
    public bool Busy
    {
        get => _anim.Enabled;
        set { if (value != _anim.Enabled) { _anim.Enabled = value; Invalidate(); } }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _anim.Dispose();
        base.Dispose(disposing);
    }

    public StepBar()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Height = 30;
        _anim.Tick += (_, _) => { _phase = (_phase + 0.012f) % 2f; Invalidate(); };
    }

    public void Set(double value, string right)
    {
        _value = Math.Clamp(value, 0, 1);
        _right = right;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent?.BackColor ?? SystemColors.Control);
        float h = Height - 2, r = h / 2;
        var box = new RectangleF(0.5f, 0.5f, Width - 1.5f, h);
        using (var track = Pill(box, r))
        using (var bg = new SolidBrush(Color.FromArgb(232, 234, 239)))
            g.FillPath(bg, track);

        if (Busy)
        {
            float w = box.Width * 0.22f, t = _phase <= 1 ? _phase : 2 - _phase;
            using var mp = Pill(new RectangleF(box.X + (box.Width - w) * t, box.Y, w, h), r);
            using var mb = new SolidBrush(ControlPaint.Light(Accent, 0.9f)); // 글자가 위에 겹쳐도 읽히게 옅게
            g.FillPath(mb, mp);
        }
        else if (_value > 0)
        {
            var fill = new RectangleF(box.X, box.Y, Math.Max(h, box.Width * (float)_value), h);
            var c = Muted ? Color.FromArgb(160, 165, 175) : Accent;
            using var fp = Pill(fill, r);
            using var br = new LinearGradientBrush(fill, ControlPaint.Light(c, 0.25f), c, LinearGradientMode.Vertical);
            g.FillPath(br, fp);
        }

        using var f = new Font("맑은 고딕", 9.5f, FontStyle.Bold);
        var text = _right;
        var sz = g.MeasureString(text, f);
        if (Busy)
        {
            using var db = new SolidBrush(Color.FromArgb(60, 64, 72));
            g.DrawString(text, f, db, box.X + (box.Width - sz.Width) / 2, box.Y + (h - sz.Height) / 2);
            return;
        }
        bool inside = box.Width * _value > sz.Width + 20;
        using var tb = new SolidBrush(inside ? Color.White : Color.FromArgb(60, 64, 72));
        float x = inside ? box.X + (float)(box.Width * _value) - sz.Width - 10 : box.X + (_value > 0 ? Math.Max(h, (float)(box.Width * _value)) : 0) + 8;
        if (x + sz.Width > box.Right - 6) x = box.Right - sz.Width - 10;
        g.DrawString(text, f, tb, x, box.Y + (h - sz.Height) / 2);
    }

    private static GraphicsPath Pill(RectangleF r, float rad)
    {
        var p = new GraphicsPath();
        float d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
        p.AddArc(r.X, r.Y, d, d, 90, 180);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 180);
        p.CloseFigure();
        return p;
    }
}

/// <summary>
/// 기존 창의 파형 자리에 나오는 저장 진행: ① m4a로 바꾸기 ② 올릴 준비(드라이브 폴더 G:에 복사) ③ 구글에 올리기.
/// ②가 초록 「완료」로 가득 차서 다 올라간 줄 알고 노트북을 끈 일이 있었다(12/17, 12/22).
/// 초록색은 구글 서버 도착을 확인한 ③에만 쓴다.
/// </summary>
public sealed class SavePanel : TableLayoutPanel
{
    private readonly Label _file = new() { AutoSize = true, Font = new Font("맑은 고딕", 10f, FontStyle.Bold), Margin = new Padding(3, 2, 3, 4) };
    private readonly StepBar _b1 = new() { Dock = DockStyle.Fill, Height = 26, Accent = Color.FromArgb(124, 77, 255) };
    private readonly StepBar _b2 = new() { Dock = DockStyle.Fill, Height = 26 };
    private readonly StepBar _b3 = new() { Dock = DockStyle.Fill, Height = 26 };
    private static readonly Color Step = Color.FromArgb(124, 77, 255);

    /// <summary>구글 도착을 기다리는 파일. 기다릴 것이 없으면 null</summary>
    public string? WaitingFile { get; private set; }
    private readonly Label _status = new() { AutoSize = true, MaximumSize = new Size(600, 0), ForeColor = Color.DimGray, Margin = new Padding(3, 4, 3, 2) };

    public SavePanel()
    {
        ColumnCount = 2;
        AutoSize = true;
        Dock = DockStyle.Fill;
        ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        Controls.Add(_file, 0, 0);
        SetColumnSpan(_file, 2);
        Controls.Add(new Label { Text = "① m4a로 바꾸기", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 10, 3) }, 0, 1);
        Controls.Add(_b1, 1, 1);
        Controls.Add(new Label { Text = "② 올릴 준비", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 10, 3) }, 0, 2);
        Controls.Add(_b2, 1, 2);
        Controls.Add(new Label { Text = "③ 구글에 올리기", AutoSize = true, Anchor = AnchorStyles.Left, Font = new Font("맑은 고딕", 9f, FontStyle.Bold), Margin = new Padding(3, 6, 10, 3) }, 0, 3);
        Controls.Add(_b3, 1, 3);
        Controls.Add(_status, 0, 4);
        SetColumnSpan(_status, 2);
    }

    public void Begin(bool willUpload)
    {
        _file.Text = "녹음을 저장하는 중…";
        _b1.Muted = false;
        _b1.Set(0, "대기");
        _b2.Accent = Step;
        WaitingFile = null;
        _b3.Busy = false;
        _b3.Muted = !willUpload;
        if (willUpload) { _b2.Muted = false; _b2.Set(0, "대기"); _b3.Set(0, "대기"); }
        else { _b2.Muted = true; _b2.Set(1, "하지 않음"); _b3.Set(1, "올리지 않음 — 노트북에만 저장"); }
        _status.Text = "";
    }

    public void Report(FinalizeProgress p)
    {
        _file.Text = "저장하는 중: " + p.FileName;
        if (p.Stage == "encode") _b1.Set(p.Fraction, $"{p.Fraction * 100:0}%");
        else if (p.Stage == "copy")
        {
            _b1.Set(1, "완료");
            _b2.Muted = false;
            _b2.Set(p.Fraction, $"{p.Fraction * 100:0}%");
        }
    }

    public void Finish(FinalizeResult r)
    {
        if (r.Item != null)
        {
            _file.Text = r.Item.FileName;
            _b1.Set(1, "완료");
            var mb = r.Item.Size / 1048576.0;
            if (r.Ok && r.Item.Uploaded)
            {
                _b2.Muted = false;
                _b2.Set(1, $"준비됨 · {mb:0.0}MB");
                _status.Text = ""; // 구글로 올라가는 동안의 안내는 바로 아래 줄에 나온다
                WaitingFile = r.Item.FileName;
            }
            else if (r.Ok)
            {
                _status.Text = $"💻 노트북에만 저장했습니다({mb:0.0}MB). 아래 「☁ 드라이브에 올리기」로 나중에 올릴 수 있습니다.";
                _status.ForeColor = Color.DimGray;
            }
            else
            {
                _b2.Muted = false;
                _b2.Accent = Color.FromArgb(200, 40, 40);
                _b2.Set(0.02, "못 넣음");
                _b3.Set(0, "아직 못 올림");
                _status.Text = "⚠ " + r.Message;
                _status.ForeColor = Color.DarkRed;
            }
        }
        else
        {
            _status.Text = (r.Ok ? "" : "⚠ ") + r.Message;
            _status.ForeColor = r.Ok ? Color.DimGray : Color.DarkRed;
        }
        if (!r.Ok) SystemSounds.Exclamation.Play();
    }

    /// <summary>③ 막대를 지금 상태로. 다 끝났으면(또는 더 볼 것이 없으면) true</summary>
    public bool ShowCloud(CloudWatch.Step step, string text)
    {
        _b3.Muted = step == CloudWatch.Step.Unconfirmed;
        _b3.Busy = step == CloudWatch.Step.Uploading;
        _b3.Accent = step switch
        {
            CloudWatch.Step.Done => Color.FromArgb(30, 150, 80),
            CloudWatch.Step.Waiting => Color.FromArgb(200, 40, 40),
            _ => Color.FromArgb(240, 150, 30),
        };
        _b3.Set(step == CloudWatch.Step.Done ? 1 : step == CloudWatch.Step.Waiting ? 0.02 : 0, text);
        if (step is not (CloudWatch.Step.Done or CloudWatch.Step.Unconfirmed)) return false;
        WaitingFile = null;
        return true;
    }
}
