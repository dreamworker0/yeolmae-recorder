using System.Diagnostics;
using YeolmaeRecorder.Core;

namespace YeolmaeRecorder.App;

/// <summary>메인 창: 수업 목록(눌러서 녹음), 녹음 상태, 설정. X를 누르면 트레이로 숨는다.</summary>
public sealed class MainForm : Form
{
    private readonly TrayApp _app;

    private readonly Label _lblSchedule = new() { AutoSize = true, Padding = new Padding(2, 4, 2, 4) };
    private readonly ListView _list = new()
    {
        View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false,
        Dock = DockStyle.Fill, HeaderStyle = ColumnHeaderStyle.Nonclickable,
    };
    private readonly Button _btnStartSelected = new() { Text = "🎙️ 선택한 수업 녹음 시작", AutoSize = true, Padding = new Padding(6, 3, 6, 3) };
    private readonly Button _btnStartFree = new() { Text = "수업 없이 바로 녹음", AutoSize = true, Padding = new Padding(6, 3, 6, 3) };

    private readonly Label _lblState = new() { AutoSize = true, Font = new Font("맑은 고딕", 11f, FontStyle.Bold) };
    private readonly Label _lblTime = new() { AutoSize = true, Font = new Font("맑은 고딕", 22f, FontStyle.Bold), Text = "00:00:00" };
    private readonly WaveformView _meter = new() { Dock = DockStyle.Top, Height = 96 };
    private readonly SavePanel _save = new() { Visible = false };
    private readonly System.Windows.Forms.Timer _saveHide = new() { Interval = 30000 };
    private readonly Button _btnPause = new()
    {
        Text = "⏸ 일시 정지", AutoSize = true, Padding = new Padding(10, 4, 10, 4),
        BackColor = Color.FromArgb(245, 176, 60), ForeColor = Color.Black, FlatStyle = FlatStyle.Flat,
        Font = new Font("맑은 고딕", 12f, FontStyle.Bold),
    };
    private readonly Button _btnMark = new()
    {
        Text = "◆ 수업 바뀜 표시", AutoSize = true, Padding = new Padding(6, 2, 6, 2),
        BackColor = Color.FromArgb(70, 110, 190), ForeColor = Color.White, FlatStyle = FlatStyle.Flat,
        Font = new Font("맑은 고딕", 10f, FontStyle.Bold), Anchor = AnchorStyles.Right,
    };
    private readonly ToolTip _tips = new();
    private readonly Label _lblHint = new() { AutoSize = true, MaximumSize = new Size(600, 0), ForeColor = Color.DimGray };
    private readonly Button _btnStop = new()
    {
        Text = "■ 녹음 정지", AutoSize = true, Padding = new Padding(10, 4, 10, 4),
        BackColor = Color.FromArgb(200, 40, 40), ForeColor = Color.White, FlatStyle = FlatStyle.Flat,
        Font = new Font("맑은 고딕", 12f, FontStyle.Bold),
    };

    private readonly ComboBox _cmbMic = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 230 };
    private readonly Button _btnMicRefresh = new() { Text = "새로고침", AutoSize = true };
    private readonly Label _lblVolume = new() { AutoSize = true };
    private readonly Button _btnVol100 = new() { Text = "입력 볼륨 100%로", AutoSize = true };
    private readonly Label _lblDrive = new() { AutoSize = true, MaximumSize = new Size(600, 0) };
    private readonly Button _btnChooseDrive = new() { Text = "저장 폴더 고르기…", AutoSize = true };
    private readonly Button _btnAutoDrive = new() { Text = "자동 찾기", AutoSize = true };
    private readonly CheckBox _chkAutoStart = new() { Text = "윈도우를 켜면 자동 실행", AutoSize = true };
    private readonly Button _btnLogs = new() { Text = "기록(로그) 폴더 열기", AutoSize = true };
    private readonly Label _lblPending = new() { AutoSize = true, MaximumSize = new Size(600, 0) };
    private readonly Button _btnRetry = new() { Text = "드라이브에 다시 올리기", AutoSize = true };
    private readonly Label _lblHeld = new() { AutoSize = true, ForeColor = Color.FromArgb(60, 64, 72) };
    private readonly Button _btnUploadHeld = new() { Text = "☁ 드라이브에 올리기", AutoSize = true };

    private readonly System.Windows.Forms.Timer _fast = new() { Interval = 50 };
    private readonly System.Windows.Forms.Timer _slow = new() { Interval = 3000 };
    private DateTime _quietSince = DateTime.MaxValue;
    private bool _fillingMics;

    public MainForm(TrayApp app)
    {
        _app = app;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96f, 96f); // 화면 배율(150% 등)에 맞춰 키운다
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "열매똑똑 녹음" + (app.TestMode ? " [시험 모드: 드라이브에 올리지 않음]" : "");
        Font = new Font("맑은 고딕", 10f);
        Icon = AppIcon.Get();
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(640, 640);
        MinimumSize = new Size(560, 560);

        _list.Columns.Add("날짜", 95);
        _list.Columns.Add("시간", 105);
        _list.Columns.Add("기관", 370);

        // ── 「녹음」 탭: 수업 목록 + 녹음 상태 + 마이크 ──
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(8) };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        root.Controls.Add(_lblSchedule, 0, 0);

        var grpList = new GroupBox { Text = "수업 목록 — 두 번 누르면 그 수업으로 녹음을 시작합니다", Dock = DockStyle.Fill, Padding = new Padding(8) };
        grpList.Controls.Add(_list);
        root.Controls.Add(grpList, 0, 1);

        var startRow = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false };
        startRow.Controls.AddRange(new Control[] { _btnStartSelected, _btnStartFree });
        root.Controls.Add(startRow, 0, 2);

        var grpRec = new GroupBox { Text = "녹음", Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(10, 6, 10, 6) };
        var recTable = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2 };
        recTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        recTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        recTable.Controls.Add(_lblState, 0, 0);
        recTable.SetColumnSpan(_lblState, 2);
        recTable.Controls.Add(_lblTime, 0, 1);
        var recButtons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Right };
        recButtons.Controls.Add(_btnPause);
        recButtons.Controls.Add(_btnStop);
        _btnMark.FlatAppearance.BorderSize = 0;
        _tips.SetToolTip(_btnMark, "수업이 바뀔 때 한 번 누르세요. 지금 시각을 녹음 파일에 남깁니다.\n단축키 Ctrl+Alt+M (창이 가려져 있어도 됩니다)");
        _btnPause.FlatAppearance.BorderSize = 0;
        _btnStop.FlatAppearance.BorderSize = 0;
        // 일시 정지·정지 아래 줄에 「수업 바뀜 표시」(한 줄에 셋을 두면 창 폭을 넘는다)
        var recRight = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Anchor = AnchorStyles.Right, Margin = Padding.Empty };
        recRight.Controls.Add(recButtons, 0, 0);
        recRight.Controls.Add(_btnMark, 0, 1);
        recTable.Controls.Add(recRight, 1, 1);
        // 파형 자리: 녹음 중에는 파형, 저장·업로드하는 동안과 끝난 뒤 30초는 저장 진행 막대
        var meterHost = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1, Margin = Padding.Empty };
        meterHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        meterHost.Controls.Add(_meter, 0, 0);
        meterHost.Controls.Add(_save, 0, 1);
        _meter.Dock = DockStyle.Fill;
        recTable.Controls.Add(meterHost, 0, 2);
        recTable.SetColumnSpan(meterHost, 2);
        _saveHide.Tick += (_, _) => ShowSavePanel(false);
        recTable.Controls.Add(_lblHint, 0, 3);
        recTable.SetColumnSpan(_lblHint, 2);
        var micRow = Row(new Label { Text = "마이크", AutoSize = true }, _cmbMic, _lblVolume, _btnVol100);
        recTable.Controls.Add(micRow, 0, 4);
        recTable.SetColumnSpan(micRow, 2);
        var pendRow = Row(_lblPending, _btnRetry, _lblHeld, _btnUploadHeld);
        recTable.Controls.Add(pendRow, 0, 5);
        recTable.SetColumnSpan(pendRow, 2);
        grpRec.Controls.Add(recTable);
        root.Controls.Add(grpRec, 0, 3);

        // ── 「설정」 탭 ──
        var set = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(12) };
        set.Controls.Add(Row(new Label { Text = "녹음 저장 폴더 (이 폴더 바로 아래에 저장합니다)", AutoSize = true, Font = new Font(Font, FontStyle.Bold) }));
        set.Controls.Add(Row(_lblDrive));
        set.Controls.Add(Row(_btnChooseDrive, _btnAutoDrive));
        set.Controls.Add(Row(new Label { Text = "마이크 목록", AutoSize = true, Font = new Font(Font, FontStyle.Bold) }));
        set.Controls.Add(Row(_btnMicRefresh, new Label { Text = "USB 마이크를 꽂은 뒤 누르면 「녹음」 탭 목록에 나타납니다.", AutoSize = true, ForeColor = Color.DimGray }));
        set.Controls.Add(Row(new Label { Text = "기타", AutoSize = true, Font = new Font(Font, FontStyle.Bold) }));
        set.Controls.Add(Row(_chkAutoStart));
        set.Controls.Add(Row(_btnLogs));
        set.Controls.Add(Row(new Label { Text = $"버전 {Application.ProductVersion.Split('+')[0]}", AutoSize = true, ForeColor = Color.DimGray }));
        set.Controls.Add(Row(new Label { Text = $"로컬 보관 폴더: {AppPaths.Archive}\n(드라이브에 올린 녹음은 7일 뒤 노트북에서 지웁니다)", AutoSize = true, ForeColor = Color.DimGray }));

        var tabs = new TabControl { Dock = DockStyle.Fill, Padding = new Point(14, 5) };
        var tabRec = new TabPage("녹음");
        tabRec.Controls.Add(root);
        var tabSet = new TabPage("설정");
        tabSet.Controls.Add(set);
        tabs.TabPages.Add(tabRec);
        tabs.TabPages.Add(tabSet);
        Controls.Add(tabs);

        _list.DoubleClick += (_, _) => StartSelected();
        _btnStartSelected.Click += (_, _) => StartSelected();
        _btnStartFree.Click += (_, _) => _app.StartRecording(null);
        _btnStop.Click += (_, _) => _app.StopRecording();
        _btnPause.Click += (_, _) => _app.TogglePause();
        _btnMark.Click += (_, _) => _app.AddMark();
        _cmbMic.SelectedIndexChanged += (_, _) => OnMicChanged();
        _btnMicRefresh.Click += (_, _) => FillMics();
        _btnVol100.Click += (_, _) => SetVolume100();
        _btnChooseDrive.Click += (_, _) => ChooseDrive();
        _btnAutoDrive.Click += (_, _) => { _app.Settings.DriveFolder = null; _app.SaveSettings(); _app.ReloadSchedule(); };
        _chkAutoStart.CheckedChanged += (_, _) =>
        {
            if (_app.Settings.AutoStart == _chkAutoStart.Checked) return;
            _app.Settings.AutoStart = _chkAutoStart.Checked;
            _app.SaveSettings();
            AutoStart.Apply(_chkAutoStart.Checked);
        };
        _btnLogs.Click += (_, _) => Process.Start(new ProcessStartInfo("explorer.exe", $"\"{AppPaths.Logs}\"") { UseShellExecute = true });
        _btnRetry.Click += (_, _) => _app.Controller.RetryPendingUploads(announce: true);
        _btnUploadHeld.Click += (_, _) => _app.UploadHeldNow();

        _fast.Tick += (_, _) => FastTick();
        _slow.Tick += (_, _) => SlowRefresh();

        VisibleChanged += (_, _) =>
        {
            _fast.Enabled = _slow.Enabled = Visible;
            if (Visible) { RefreshAll(); }
        };
        Shown += (_, _) => FitToScreen();
        VisibleChanged += (_, _) => { if (Visible) FitToScreen(); };
        FormClosing += (_, e) =>
        {
            if (e.CloseReason == CloseReason.UserClosing && !_app.Exiting)
            {
                e.Cancel = true; // 끄지 않고 트레이로 숨김
                Hide();
            }
        };
        ResumeLayout(true);
    }

    private static FlowLayoutPanel Row(params Control[] items)
    {
        var p = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true, Margin = new Padding(0, 2, 0, 2) };
        foreach (var c in items) { c.Margin = new Padding(3, 4, 6, 4); p.Controls.Add(c); }
        return p;
    }

    private void StartSelected()
    {
        if (_list.SelectedItems.Count == 0 || _list.SelectedItems[0].Tag is not ClassInfo cls)
        {
            MessageBox.Show(this, "목록에서 수업을 먼저 고르세요.", "열매똑똑 녹음");
            return;
        }
        _app.StartRecording(cls);
    }

    public void RefreshAll()
    {
        FillSchedule();
        FillMics();
        SlowRefresh();
        RefreshRecording();
    }

    public void FillSchedule()
    {
        var s = _app.Schedule;
        var now = DateTimeOffset.Now;
        if (s == null)
        {
            _lblSchedule.Text = "⚠ 수업표를 읽지 못했습니다. 녹음은 「수업 없이 바로 녹음」으로 할 수 있습니다.";
            _lblSchedule.ForeColor = Color.DarkRed;
        }
        else
        {
            var stale = s.IsStale(now);
            _lblSchedule.Text = (stale ? "⚠ 수업표 오래됨 — " : "수업표 ") +
                                $"{s.Generated:M/d HH:mm} 기준 ({s.LoadedFrom})" +
                                (stale ? ". 집 PC가 꺼져 있을 수 있습니다. 녹음은 그대로 할 수 있습니다." : "");
            _lblSchedule.ForeColor = stale ? Color.DarkRed : Color.DarkGreen;
        }

        var selectedId = _list.SelectedItems.Count > 0 && _list.SelectedItems[0].Tag is ClassInfo sel ? sel.Id : null;
        _list.BeginUpdate();
        _list.Items.Clear();
        var bold = new Font(_list.Font, FontStyle.Bold);
        foreach (var c in s?.Upcoming(now) ?? Enumerable.Empty<ClassInfo>())
        {
            var day = c.Start.ToString("M/d (ddd)", new System.Globalization.CultureInfo("ko-KR"));
            var it = new ListViewItem(new[] { day, $"{c.Start:HH:mm}~{c.End:HH:mm}", c.Org }) { Tag = c };
            if (c.Start.Date == now.Date) it.Font = bold;
            if (now >= c.Start - Schedule.MatchBefore && now <= c.End) it.BackColor = Color.FromArgb(255, 245, 200);
            if (_app.Controller.Current?.ClassId == c.Id) { it.BackColor = Color.FromArgb(255, 215, 215); it.Text = "● " + day; }
            _list.Items.Add(it);
            if (c.Id == selectedId) it.Selected = true;
        }
        if (_list.Items.Count == 0) _list.Items.Add(new ListViewItem(new[] { "", "", "(다가오는 수업이 없습니다)" }) { Tag = null, ForeColor = Color.Gray });
        for (int i = 0; i < _list.Columns.Count; i++) _list.AutoResizeColumn(i, ColumnHeaderAutoResizeStyle.ColumnContent);
        _list.Columns[0].Width += LogicalToDeviceUnits(12); // 굵은 글씨(오늘) 여유
        _list.Columns[1].Width += LogicalToDeviceUnits(12);
        _list.EndUpdate();

        var drive = _app.DriveFolder;
        _lblDrive.Text = drive != null
            ? $"저장 폴더: {drive}" + (string.IsNullOrEmpty(_app.Settings.DriveFolder) ? " (자동으로 찾음)" : " (직접 고름)")
            : "⚠ 저장 폴더(0.열매똑똑작업)를 찾지 못했습니다. Drive 데스크톱이 켜져 있는지 확인하거나 「저장 폴더 고르기」로 고르세요.";
        _lblDrive.ForeColor = drive != null ? SystemColors.ControlText : Color.DarkRed;
        _chkAutoStart.Checked = _app.Settings.AutoStart;
    }


    private void FillMics()
    {
        if (_app.Controller.IsRecording) return;
        _fillingMics = true;
        try
        {
            _cmbMic.Items.Clear();
            var mics = MicDevices.List();
            string? current = null;
            try { using var d = MicDevices.Resolve(_app.Settings.MicId); current = d.ID; } catch { }
            foreach (var m in mics)
            {
                int i = _cmbMic.Items.Add(new MicItem(m));
                if (m.Id == current) _cmbMic.SelectedIndex = i;
            }
            if (mics.Count == 0) _cmbMic.Items.Add("(마이크 없음)");
        }
        catch (Exception ex)
        {
            Log.Error("마이크 목록을 읽지 못했습니다", ex);
        }
        finally { _fillingMics = false; }
    }

    private void OnMicChanged()
    {
        if (_fillingMics || _cmbMic.SelectedItem is not MicItem m) return;
        _app.Settings.MicId = m.Info.Id;
        _app.SaveSettings();
        Log.Info($"마이크 변경: {m.Info.Name}");
        SlowRefresh();
    }

    private sealed record MicItem(MicInfo Info)
    {
        public override string ToString() => Info.Name;
    }

    private void SlowRefresh()
    {
        try
        {
            using var d = MicDevices.Resolve(_app.Settings.MicId);
            var v = d.AudioEndpointVolume;
            var pct = (int)Math.Round(v.MasterVolumeLevelScalar * 100);
            bool low = pct < 90 || v.Mute;
            _lblVolume.Text = $"입력 볼륨 {pct}%" + (v.Mute ? " (음소거!)" : "") + (low ? " ⚠ 작게 녹음됨" : "");
            _lblVolume.ForeColor = low ? Color.DarkRed : SystemColors.ControlText;
            _btnVol100.Visible = low;
        }
        catch
        {
            _lblVolume.Text = "⚠ 마이크를 찾지 못했습니다";
            _lblVolume.ForeColor = Color.DarkRed;
            _btnVol100.Visible = false;
        }

        var pending = Finalizer.Pending().Count;
        _lblPending.Text = pending == 0 ? "드라이브에 못 올린 녹음 없음" : $"⚠ 드라이브에 아직 못 올린 녹음 {pending}개";
        if (!_app.DriveAppRunning)
            _lblPending.Text = "⚠ Drive 데스크톱이 꺼져 있습니다. 녹음이 구글로 올라가지 않으니 시작 메뉴에서 「Google Drive」를 켜 주세요.\n" + _lblPending.Text;
        _lblPending.ForeColor = pending == 0 && _app.DriveAppRunning ? Color.DimGray : Color.DarkRed;
        _btnRetry.Visible = pending > 0;
        var held = Finalizer.HeldItems().Count;
        _lblHeld.Text = held > 0 ? $"  ·  💻 올리지 않고 둔 녹음 {held}개" : "";
        _lblHeld.Visible = _btnUploadHeld.Visible = held > 0;
        _btnUploadHeld.Enabled = !_app.Controller.IsFinalizing;
    }

    private void SetVolume100()
    {
        try
        {
            using var d = MicDevices.Resolve(_app.Settings.MicId);
            d.AudioEndpointVolume.MasterVolumeLevelScalar = 1f;
            d.AudioEndpointVolume.Mute = false;
            Log.Info($"입력 볼륨 100%로 변경: {d.FriendlyName}");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "볼륨을 바꾸지 못했습니다: " + ex.Message, "열매똑똑 녹음");
        }
        SlowRefresh();
    }

    private void ChooseDrive()
    {
        using var dlg = new FolderBrowserDialog
        {
            Description = "녹음을 저장할 「0.열매똑똑작업」 폴더를 고르세요 (그 바로 아래에 저장됩니다)",
            UseDescriptionForTitle = true,
            SelectedPath = _app.DriveFolder ?? "",
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _app.Settings.DriveFolder = dlg.SelectedPath;
        _app.SaveSettings();
        Log.Info($"저장 폴더 직접 고름: {dlg.SelectedPath}");
        _app.ReloadSchedule();
    }

    // ───────── 저장 진행(파형 자리) ─────────

    private void ShowSavePanel(bool show)
    {
        _saveHide.Stop();
        _save.Visible = show;
        _meter.Visible = !show;
    }

    public void BeginSave(bool willUpload)
    {
        _save.Begin(willUpload);
        ShowSavePanel(true);
    }

    public void ReportSave(FinalizeProgress p)
    {
        if (!_save.Visible) ShowSavePanel(true);
        _save.Report(p);
    }

    public void FinishSave(FinalizeResult r)
    {
        if (!_save.Visible) ShowSavePanel(true);
        _save.Finish(r);
        if (_save.WaitingFile != null) UpdateSaveCloud();
        else if (r.Ok) _saveHide.Start(); // 성공이면 30초 뒤 파형으로 돌아간다(경고가 있으면 남겨 둔다)
    }

    /// <summary>「③ 구글에 올리기」 막대를 1초마다 고친다. 다 올라가면 30초 뒤 파형으로 돌아간다.</summary>
    public void UpdateSaveCloud()
    {
        if (!_save.Visible && Visible) return;
        if (_save.WaitingFile is not { } f) return;
        var (step, text) = _app.Cloud.BarFor(f);
        if (_save.ShowCloud(step, text)) _saveHide.Start();
    }

    /// <summary>창이 작업 표시줄 밑으로 들어가거나 화면 밖으로 나가지 않게 맞춘다(150% 배율 노트북 화면 대비).</summary>
    public void FitToScreen()
    {
        if (WindowState != FormWindowState.Normal) return;
        var wa = Screen.FromControl(this).WorkingArea;
        int w = Math.Min(Width, wa.Width), h = Math.Min(Height, wa.Height);
        if (w != Width || h != Height) Size = new Size(w, h);
        int x = Math.Clamp(Left, wa.Left, Math.Max(wa.Left, wa.Right - Width));
        int y = Math.Clamp(Top, wa.Top, Math.Max(wa.Top, wa.Bottom - Height));
        if (x != Left || y != Top) Location = new Point(x, y);
    }

    public void RefreshRecording()
    {
        if (_app.Controller.IsRecording && _save.Visible) ShowSavePanel(false);
        var c = _app.Controller;
        bool rec = c.IsRecording;
        bool paused = c.IsPaused;
        _btnStop.Enabled = rec;
        _btnStop.BackColor = rec ? Color.FromArgb(200, 40, 40) : Color.Silver;
        _btnPause.Enabled = rec;
        _btnMark.Enabled = rec;
        _btnMark.BackColor = rec ? Color.FromArgb(70, 110, 190) : Color.Silver;
        int marks = c.Current?.Marks.Count ?? 0;
        _btnMark.Text = marks > 0 ? $"◆ 수업 바뀜 표시 ({marks})" : "◆ 수업 바뀜 표시";
        _btnPause.Text = paused ? "▶ 다시 녹음" : "⏸ 일시 정지";
        _btnPause.BackColor = !rec ? Color.Silver : paused ? Color.FromArgb(30, 150, 80) : Color.FromArgb(245, 176, 60);
        _btnPause.ForeColor = paused ? Color.White : Color.Black;
        _cmbMic.Enabled = _btnMicRefresh.Enabled = !rec;
        _lblTime.ForeColor = paused ? Color.Gray : SystemColors.ControlText;
        if (rec && paused)
        {
            _meter.State = WaveformView.Mode.Paused;
            UpdatePausedLabel();
            _lblHint.Text = "쉬는 시간이 끝나면 「▶ 다시 녹음」을 누르세요. 같은 파일에 이어서 녹음됩니다.";
            _lblHint.ForeColor = Color.FromArgb(160, 100, 0);
            _lblHint.BackColor = Color.Transparent;
            _quietSince = DateTime.MaxValue;
        }
        else if (rec)
        {
            _meter.State = WaveformView.Mode.Recording;
            _lblState.Text = $"● 녹음 중 — {c.CurrentLabel}";
            _lblState.ForeColor = Color.FromArgb(200, 30, 30);
        }
        else
        {
            _lblState.Text = c.IsFinalizing ? "저장하는 중… (m4a 변환 → 드라이브 복사)" : "대기 중";
            _lblState.ForeColor = SystemColors.ControlText;
            _lblTime.Text = "00:00:00";
            _meter.State = WaveformView.Mode.Idle;
            _meter.Clear();
            if (!c.IsFinalizing && _app.Cloud.Status() is { } cloud)
            {
                _lblHint.Text = cloud.Text;
                _lblHint.ForeColor = cloud.Level switch { 0 => Color.FromArgb(20, 120, 60), 1 => Color.FromArgb(190, 100, 0), _ => Color.DarkRed };
            }
            else
            {
                _lblHint.Text = c.IsFinalizing ? "" : "「일시 정지」·「녹음 정지」는 녹음 중에만 눌립니다. 위 목록에서 수업을 두 번 누르거나 「수업 없이 바로 녹음」을 누르세요.";
                _lblHint.ForeColor = Color.DimGray;
            }
            _lblHint.BackColor = Color.Transparent;
            _quietSince = DateTime.MaxValue;
        }
    }

    private void UpdatePausedLabel()
    {
        var c = _app.Controller;
        var since = c.PausedSince is { } p ? DateTime.Now - p : TimeSpan.Zero;
        _lblState.Text = $"⏸ 일시 정지 중 ({(int)since.TotalMinutes}분 {since.Seconds:00}초째) — {c.CurrentLabel}";
        _lblState.ForeColor = Color.FromArgb(190, 120, 0);
    }

    private void FastTick()
    {
        var c = _app.Controller;
        if (!c.IsRecording) return;
        var peak = c.ReadPeak();
        var t = c.Elapsed;
        _lblTime.Text = $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";
        if (c.IsPaused)
        {
            UpdatePausedLabel(); // 파형은 멈춘 채로 둔다
            return;
        }
        _meter.Push(peak);

        if (peak < 0.003f)
        {
            if (_quietSince == DateTime.MaxValue) _quietSince = DateTime.UtcNow;
        }
        else _quietSince = DateTime.MaxValue;

        bool quiet = _quietSince != DateTime.MaxValue && DateTime.UtcNow - _quietSince > TimeSpan.FromSeconds(15);
        // 처음 10초 평균 입력(시작 확인용)
        string first = c.FirstLevelDb is { } fl
            ? (fl < AudioRecorder.LowInputDb ? $"⚠ 처음 10초 입력 {fl:0}dB — 거의 안 들어옴" : $"처음 10초 입력 {fl:0}dB ✓")
            : "처음 10초 입력 확인 중…";
        bool firstBad = c.FirstLevelDb is { } f2 && f2 < AudioRecorder.LowInputDb;
        if (c.LowInputSince is { } li)
        {
            var at = TimeSpan.FromSeconds(li);
            _lblHint.Text = $"⚠ 2분 넘게 소리가 들어오지 않습니다(녹음 {(int)at.TotalHours:00}:{at.Minutes:00}:{at.Seconds:00}부터). 마이크 음소거·연결을 확인하세요. 녹음은 계속됩니다.";
            _lblHint.ForeColor = Color.White;
            _lblHint.BackColor = Color.FromArgb(200, 30, 30);
            return;
        }
        _lblHint.BackColor = Color.Transparent;
        _lblHint.Text = quiet
            ? $"⚠ 15초 넘게 소리가 거의 들어오지 않습니다. 마이크를 확인하세요.  ·  {first}"
            : c.RawApplied
                ? $"마이크: {c.DeviceName}  ·  처리 안 된 원음(Raw)  ·  {first}  ·  말할 때 파형이 출렁이면 정상입니다."
                : $"⚠ 마이크: {c.DeviceName}  ·  윈도우 잡음 제거가 켜진 채 녹음 중(먼 목소리가 작아질 수 있음)  ·  {first}";
        _lblHint.ForeColor = quiet || firstBad || !c.RawApplied ? Color.DarkRed : Color.DimGray;
    }

    // ───────── 전역 단축키 Ctrl+Alt+M = 수업 바뀜 표시 ─────────
    private const int WM_HOTKEY = 0x0312;
    private const int MarkHotkeyId = 0x4D41;
    private const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_NOREPEAT = 0x4000;

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (!RegisterHotKey(Handle, MarkHotkeyId, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.M))
            Log.Warn($"단축키 Ctrl+Alt+M을 쓸 수 없습니다(다른 프로그램이 사용 중일 수 있음, 오류 {System.Runtime.InteropServices.Marshal.GetLastWin32Error()}). 「수업 바뀜 표시」 버튼은 그대로 쓸 수 있습니다.");
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        UnregisterHotKey(Handle, MarkHotkeyId);
        base.OnHandleDestroyed(e);
    }

    // ───────── 올리는 중에 노트북을 끄려고 하면 막기 ─────────
    private const int WM_QUERYENDSESSION = 0x0011;
    private string? _blockReason;

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool ShutdownBlockReasonCreate(IntPtr hWnd, string reason);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShutdownBlockReasonDestroy(IntPtr hWnd);

    /// <summary>윈도우 종료 화면에 보일 까닭을 정한다. null이면 종료를 막지 않는다.</summary>
    public void SetShutdownBlock(string? reason)
    {
        if (reason == _blockReason) return;
        _blockReason = reason;
        if (reason != null) ShutdownBlockReasonCreate(Handle, reason);
        else ShutdownBlockReasonDestroy(Handle);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_QUERYENDSESSION)
        {
            _app.UpdateShutdownBlock(); // 1초마다 갱신하지만 바로 지금 상태로 판단한다
            if (_blockReason != null)
            {
                Log.Warn("노트북 종료를 잠시 막음: " + _blockReason);
                _app.ShowMain(); // 보이는 창이 없는 앱은 윈도우가 기다려 주지 않을 수 있다
                m.Result = IntPtr.Zero;
                return;
            }
        }
        if (m.Msg == WM_HOTKEY && m.WParam.ToInt32() == MarkHotkeyId)
        {
            _app.AddMark();
            return;
        }
        base.WndProc(ref m);
    }
}
