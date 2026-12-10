using System.Media;
using YeolmaeRecorder.Core;

namespace YeolmaeRecorder.App;

/// <summary>
/// 맨 앞에 뜨는 큰 버튼 하나짜리 창. 수업 1분 전 알림, 녹음 멈춤 알림, 정리 안 된 녹음 복구에 쓴다.
/// 버튼을 눌러야만 동작한다(자동으로 녹음하지 않음).
/// </summary>
public sealed class AlertForm : Form
{
    public string? Key { get; init; }

    public AlertForm(string title, string? headline, string buttonText, string? note, Action onClick, string closeText = "닫기")
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = title;
        Font = new Font("맑은 고딕", 11f);
        Icon = TrayIcons.Get(false, false);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        ShowInTaskbar = true;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(18);

        var panel = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Location = new Point(14, 12) };

        if (!string.IsNullOrEmpty(headline))
        {
            panel.Controls.Add(new Label
            {
                Text = headline, AutoSize = true, MaximumSize = new Size(620, 0),
                Font = new Font("맑은 고딕", 11f, FontStyle.Bold), Margin = new Padding(3, 3, 3, 10),
            });
        }

        var btn = new Button
        {
            Text = buttonText,
            AutoSize = true,
            Padding = new Padding(16, 12, 16, 12),
            Font = new Font("맑은 고딕", 15f, FontStyle.Bold),
            BackColor = Color.FromArgb(200, 40, 40),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat,
            MinimumSize = new Size(480, 0),
        };
        btn.Click += (_, _) =>
        {
            Close();
            onClick();
        };
        panel.Controls.Add(btn);

        if (!string.IsNullOrEmpty(note))
        {
            panel.Controls.Add(new Label
            {
                Text = note, AutoSize = true, MaximumSize = new Size(620, 0),
                ForeColor = Color.DarkRed, Margin = new Padding(3, 10, 3, 3),
            });
        }

        var close = new Button { Text = closeText, AutoSize = true, Margin = new Padding(3, 12, 3, 3) };
        close.Click += (_, _) => Close();
        panel.Controls.Add(close);

        Controls.Add(panel);
        ResumeLayout(true);
        AcceptButton = btn;
        CancelButton = close;

        Shown += (_, _) =>
        {
            Activate();
            btn.Focus();
            SystemSounds.Exclamation.Play();
        };
    }

    /// <summary>수업 1분 전 알림.</summary>
    public static AlertForm ForClass(ClassInfo cls, bool recordingOther, Action<ClassInfo> onStart) =>
        new("열매똑똑 녹음 — 곧 수업이 시작됩니다", null,
            $"🎙️ {cls.Org} {cls.Start:HH:mm}~{cls.End:HH:mm} — 녹음 시작",
            recordingOther ? "지금 녹음 중인 것은 정지·저장하고, 이 수업 녹음을 새로 시작합니다." : null,
            () => onStart(cls));
}
