using YeolmaeRecorder.Core;

namespace YeolmaeRecorder.App;

/// <summary>
/// 트레이에 상주하는 앱 본체. 수업표를 주기적으로 읽고, 수업 1분 전에 알림 창을 띄운다.
/// </summary>
public sealed class TrayApp : ApplicationContext
{
    private static readonly TimeSpan AlertBefore = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan AlertLateUntil = TimeSpan.FromMinutes(30); // 노트북을 늦게 켰을 때

    private readonly NotifyIcon _tray;
    private readonly ContextMenuStrip _menu = new();
    private readonly MainForm _main;
    private readonly System.Windows.Forms.Timer _tick = new() { Interval = 1000 };
    private readonly HashSet<string> _alerted = new();
    private readonly ClassInfo? _fakeClass;
    private AlertForm? _alert;
    private int _seconds;
    private bool _reloading;
    private bool _exitWhenIdle;
    private int _pendingCount;
    private int _orphanCount;
    /// <summary>Drive 데스크톱이 켜져 있는지(10초마다 확인).</summary>
    public bool DriveAppRunning { get; private set; } = true;
    private AlertForm? _recoveryForm;

    public Settings Settings { get; }
    public Schedule? Schedule { get; private set; }
    public string? DriveFolder { get; private set; }
    public RecordingController Controller { get; }
    /// <summary>녹음이 구글 서버까지 올라갔는지 지켜봄</summary>
    public CloudWatch Cloud { get; }
    public bool TestMode { get; }
    public bool FakeDrive { get; }
    public bool Exiting { get; private set; }

    public TrayApp(bool startup, int? fakeClassInMinutes, bool startRecordingNow = false)
    {
        TestMode = fakeClassInMinutes != null;
        Settings = Settings.Load();
        // --fake-drive: 시험 모드에서만. 진짜 드라이브 대신 data\fake-drive 폴더로 「올린다」(저장 진행 창 시험용, 설정에 저장하지 않음).
        FakeDrive = TestMode && Environment.GetCommandLineArgs().Contains("--fake-drive");
        if (FakeDrive)
        {
            var fd = Path.Combine(AppPaths.Root, "fake-drive");
            Directory.CreateDirectory(fd);
            Settings.DriveFolder = fd;
        }
        Log.Info($"앱 시작 (버전 {Application.ProductVersion}{(startup ? ", 자동 실행" : "")}{(TestMode ? ", 시험 모드" : "")})");

        if (TestMode)
        {
            var start = DateTimeOffset.Now.AddMinutes(fakeClassInMinutes!.Value);
            _fakeClass = new ClassInfo
            {
                Id = "test-" + start.ToUnixTimeSeconds(),
                Org = "시험기관",
                StartText = start.ToString("yyyy-MM-ddTHH:mm:sszzz"),
                EndText = start.AddMinutes(10).ToString("yyyy-MM-ddTHH:mm:sszzz"),
            };
        }
        else
        {
            AutoStart.Apply(Settings.AutoStart);
        }

        Cloud = null!; // 창이 먼저 있어야 만들 수 있다
        _main = new MainForm(this);
        _ = _main.Handle; // 뒤 스레드에서 BeginInvoke 하려면 핸들이 필요

        Controller = new RecordingController(_main, () => Settings, () => Schedule, upload: !TestMode || FakeDrive);
        Cloud = new CloudWatch(_main, () => DriveAppRunning);
        // 시험 모드 --offline-test: 인터넷이 끊긴 것처럼 흉내 낸다
        if (TestMode && Environment.GetCommandLineArgs().Contains("--offline-test")) Cloud.Online = () => false;
        Cloud.Changed += OnCloudChanged;
        Cloud.Notice += ShowNotice;
        Controller.CopiedToDrive += Cloud.Rescan;
        Controller.Changed += OnChanged;
        Controller.Notice += ShowNotice;
        Controller.Interrupted += ShowInterrupted;
        Controller.LowInputWarning += ShowLowInput;
        Controller.LowInputCleared += ClearLowInput;
        Controller.FirstLevelMeasured += OnFirstLevel;
        // --lowinput-test 초,초: 시험 모드에서만. 그 파일 위치 동안 소리를 0으로(마이크를 막은 것처럼)
        if (TestMode)
        {
            var args = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(args, "--lowinput-test");
            if (i >= 0 && i + 2 < args.Length && double.TryParse(args[i + 1], out var from) && double.TryParse(args[i + 2], out var to))
            {
                AudioRecorder.TestMuteWindow = (from, to);
                int j = Array.IndexOf(args, "--lowinput-after");
                if (j >= 0 && j + 1 < args.Length && int.TryParse(args[j + 1], out var after))
                    AudioRecorder.LowInputAfter = TimeSpan.FromSeconds(after);
                Log.Info($"시험: 파일 위치 {from}~{to}초 동안 입력을 0으로 만듭니다.");
            }
        }
        Controller.SaveProgress += p => _main.ReportSave(p);
        Controller.SaveDone += r => _main.FinishSave(r);

        // 윈도우 종료·로그아웃: 마무리할 시간이 없으니 녹음만 안전하게 닫고, 다음 실행 때 마무리
        Microsoft.Win32.SystemEvents.SessionEnding += OnSessionEnding;
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;

        _tray = new NotifyIcon
        {
            Icon = TrayIcons.Get(false, false),
            Text = "열매똑똑 녹음",
            Visible = true,
            ContextMenuStrip = _menu,
        };
        _tray.DoubleClick += (_, _) => ShowMain();
        _tray.BalloonTipClicked += (_, _) => ShowMain();
        _menu.Opening += (_, _) => BuildMenu();

        _tick.Tick += (_, _) => Tick();
        _tick.Start();

        ReloadSchedule();
        _main.BeginInvoke(Cloud.Rescan); // 지난번에 다 못 올리고 꺼진 녹음이 있으면 이어서 지켜본다
        try { Finalizer.CleanupOld(DateTimeOffset.Now); } catch (Exception ex) { Log.Error("오래된 로컬 원본 정리 실패", ex); }

        if (startup)
            _tray.ShowBalloonTip(4000, "열매똑똑 녹음", "켜졌습니다. 수업 1분 전에 알림 창이 뜹니다.", ToolTipIcon.Info);
        else
            ShowMain();

        // 지난번에 마무리되지 못한 녹음이 있으면 알려 준다.
        // --finalize-orphans: 시험 모드에서만. 알림 창 없이 정리 안 된 녹음을 바로 마무리(복구 시험용)
        if (TestMode && Environment.GetCommandLineArgs().Contains("--finalize-orphans"))
            _main.BeginInvoke(() => { CheckOrphans(prompt: false); FinalizeOrphansNow(); });
        else
            _main.BeginInvoke(() => CheckOrphans(prompt: true));

        if (startRecordingNow && TestMode)
            _main.BeginInvoke(() => StartRecording(null, confirmSwitch: false)); // 강제 종료 시험용

        // --pause-test: 시험 모드에서만. 6초에 일시 정지 → 20초에 다시 녹음 → 28초에 정지(녹음 길이 약 14초가 나와야 함)
        if (startRecordingNow && TestMode && Environment.GetCommandLineArgs().Contains("--pause-test"))
        {
            int sec = 0;
            var t = new System.Windows.Forms.Timer { Interval = 1000 };
            t.Tick += (_, _) =>
            {
                sec++;
                if (sec is 4 or 24 && Environment.GetCommandLineArgs().Contains("--mark-test")) AddMark();
                if (sec == 6) TogglePause();
                else if (sec == 20) TogglePause();
                else if (sec == 28) { t.Stop(); Controller.Stop(); }
            };
            t.Start();
        }

        // --stop-after N: 시험 모드에서만. 녹음 시작 N초 뒤 정지·저장(입력 없음 경고 시험용)
        if (startRecordingNow && TestMode)
        {
            var args = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(args, "--stop-after");
            if (i >= 0 && i + 1 < args.Length && int.TryParse(args[i + 1], out var stopAt))
            {
                int sec2 = 0;
                var t2 = new System.Windows.Forms.Timer { Interval = 1000 };
                t2.Tick += (_, _) => { if (++sec2 >= stopAt) { t2.Stop(); OpenSaveProgress(willUpload: !TestMode || FakeDrive); Controller.Stop(showProgress: true); } };
                t2.Start();
            }
        }

        // --save-test: 시험 모드에서만. 8초에 정지 창 → 12초에 「노트북에만 저장」으로 정지 → 20초에 「드라이브에 올리기」
        if (startRecordingNow && TestMode && Environment.GetCommandLineArgs().Contains("--save-test"))
        {
            int sec = 0;
            StopDialog? dlg = null;
            var t = new System.Windows.Forms.Timer { Interval = 1000 };
            t.Tick += (_, _) =>
            {
                sec++;
                if (sec == 8) { dlg = new StopDialog(Controller.CurrentLabel, Controller.Elapsed, TestMode && !FakeDrive); dlg.Show(); Log.Info("시험: 정지 창 띄움"); }
                else if (sec == 12)
                {
                    dlg?.Close();
                    OpenSaveProgress(willUpload: false);
                    Controller.Stop(hold: true, showProgress: true);
                }
                else if (sec == 20) { t.Stop(); Log.Info("시험: 올리지 않은 녹음 올리기"); UploadHeldNow(); }
            };
            t.Start();
        }

        // --upload-held-test: 시험 모드에서만. 3초 뒤 「올리지 않고 둔 녹음」을 올린다(가짜 드라이브와 함께).
        if (TestMode && Environment.GetCommandLineArgs().Contains("--upload-held-test"))
        {
            var t = new System.Windows.Forms.Timer { Interval = 3000 };
            t.Tick += (_, _) => { t.Stop(); UploadHeldNow(); };
            t.Start();
        }

        // --quick-resume: 시험 모드에서만. 8초에 정지 → 15초 뒤 「이어서 녹음」 창이 떠야 함
        if (startRecordingNow && TestMode && Environment.GetCommandLineArgs().Contains("--quick-resume"))
        {
            var t = new System.Windows.Forms.Timer { Interval = 8000 };
            t.Tick += (_, _) => { t.Stop(); var s = Controller.Current; Controller.Stop(); PlanResumeOffer(s); };
            t.Start();
        }
    }

    // ───────── 끊김 대비 ─────────

    private void OnSessionEnding(object? sender, Microsoft.Win32.SessionEndingEventArgs e)
    {
        Log.Warn($"윈도우 {(e.Reason == Microsoft.Win32.SessionEndReasons.Logoff ? "로그아웃" : "종료")} 감지");
        Controller.Abort("윈도우 종료");
    }

    private void OnPowerModeChanged(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode == Microsoft.Win32.PowerModes.Suspend)
            Log.Warn($"노트북 절전 진입{(Controller.IsRecording ? " — 녹음 중이었음(덮개를 닫았을 수 있음)" : "")}");
        else if (e.Mode == Microsoft.Win32.PowerModes.Resume)
            Log.Info("노트북 절전 해제");
    }

    /// <summary>정리 안 된 녹음(앱이 죽었거나 노트북이 꺼졌던 것)을 찾아 알린다.</summary>
    private void CheckOrphans(bool prompt)
    {
        List<OrphanRecording> list;
        try { list = Recovery.Find(Controller.Current?.Id); }
        catch (Exception ex) { Log.Error("정리 안 된 녹음 찾기 실패", ex); return; }
        _orphanCount = list.Count;
        UpdateTray();
        if (!prompt || list.Count == 0 || _recoveryForm != null) return;

        Log.Info($"정리 안 된 녹음 {list.Count}개 발견: " + string.Join(" / ", list.Select(o => o.Describe())));
        var lines = string.Join(Environment.NewLine, list.Select(o => "• " + o.Describe()));
        _recoveryForm = new AlertForm(
            "열매똑똑 녹음 — 정리 안 된 녹음이 있습니다",
            "앱이나 노트북이 꺼져서 마무리되지 않은 녹음이 있습니다." + Environment.NewLine + lines,
            "지금 마무리 (m4a 저장 → 드라이브에 올리기)",
            "「나중에」를 눌러도 녹음은 노트북에 그대로 있습니다. 트레이 메뉴에서 언제든 마무리할 수 있습니다.",
            FinalizeOrphansNow,
            closeText: "나중에");
        _recoveryForm.FormClosed += (_, _) => _recoveryForm = null;
        _recoveryForm.Show();
    }

    private void FinalizeOrphansNow()
    {
        var list = Recovery.Find(Controller.Current?.Id);
        Controller.FinalizeOrphans(list);
        _orphanCount = 0;
        UpdateTray();
    }

    /// <summary>녹음이 저절로 멈췄을 때: 지금까지 것은 저장하고, 같은 수업으로 다시 녹음할 버튼을 띄운다.</summary>
    private void ShowInterrupted(RecordingSession s, string reason)
    {
        ClassInfo? cls = null;
        if (s.Org != null && s.ClassStart is { } a && s.ClassEnd is { } b)
            cls = new ClassInfo { Id = s.ClassId ?? "", Org = s.Org, StartText = a.ToString("o"), EndText = b.ToString("o") };

        _tray.ShowBalloonTip(6000, "녹음이 멈췄습니다", "지금까지의 녹음은 저장합니다. 다시 녹음을 시작해 주세요.", ToolTipIcon.Warning);
        _alert?.Close();
        _alert = new AlertForm(
            "열매똑똑 녹음 — 녹음이 멈췄습니다",
            $"⚠ 녹음이 멈췄습니다 ({reason})" + Environment.NewLine + "지금까지의 녹음은 저장합니다. 마이크 연결을 확인한 뒤 다시 시작해 주세요.",
            cls != null ? $"🎙️ {cls.Org} {cls.Start:HH:mm}~{cls.End:HH:mm} — 다시 녹음 시작" : "🎙️ 다시 녹음 시작",
            "다시 녹음하면 이름 뒤에 _2가 붙은 파일이 하나 더 생깁니다.",
            () => StartRecording(cls, confirmSwitch: false));
        _alert.FormClosed += (_, _) => _alert = null;
        _alert.Show();
    }

    private AlertForm? _lowInputAlert;

    /// <summary>녹음 중 2분 넘게 소리가 거의 안 들어옴: 소리 + 맨 위 경고 창 + 트레이 알림. 녹음은 계속된다.</summary>
    private void ShowLowInput(double since)
    {
        try { ShowLowInputCore(since); }
        catch (Exception ex) { Log.Error("입력 없음 경고 창을 띄우지 못했습니다", ex); }
    }

    private void ShowLowInputCore(double since)
    {
        System.Media.SystemSounds.Hand.Play();
        _tray.ShowBalloonTip(10000, "⚠ 마이크로 소리가 들어오지 않습니다",
            "2분 넘게 소리가 거의 없습니다. 녹음은 계속됩니다. 마이크 음소거·연결을 확인하세요.", ToolTipIcon.Warning);
        _lowInputAlert?.Close();
        var at = TimeSpan.FromSeconds(since);
        _lowInputAlert = new AlertForm(
            "열매똑똑 녹음 — 소리가 들어오지 않습니다",
            $"⚠ 2분 넘게 마이크로 소리가 거의 들어오지 않습니다 (녹음 {(int)at.TotalHours:00}:{at.Minutes:00}:{at.Seconds:00}부터)"
                + Environment.NewLine + "녹음은 끊기지 않고 계속되고 있습니다. 아래를 확인해 주세요."
                + Environment.NewLine + "· 마이크 음소거(노트북 F4 등 마이크 켜고 끄는 키)"
                + Environment.NewLine + "· 외장 마이크가 빠지지 않았는지, 노트북이 덮여 있지 않은지",
            "창 열어 파형 보기",
            "소리가 다시 들어오면 이 창은 저절로 닫힙니다.",
            ShowMain,
            closeText: "확인했어요");
        _lowInputAlert.FormClosed += (_, _) => _lowInputAlert = null;
        _lowInputAlert.Show();
        _main.RefreshRecording();
    }

    private void ClearLowInput()
    {
        _lowInputAlert?.Close();
        _tray.ShowBalloonTip(4000, "소리가 다시 들어옵니다", "녹음은 그대로 이어지고 있습니다.", ToolTipIcon.Info);
    }

    /// <summary>녹음 시작 후 10초: 입력이 거의 없으면 바로 알린다(정상이면 창 안 문구로만 보여 준다).</summary>
    private void OnFirstLevel(double db)
    {
        if (db >= AudioRecorder.LowInputDb) return;
        System.Media.SystemSounds.Hand.Play();
        _tray.ShowBalloonTip(8000, "⚠ 녹음은 시작됐지만 소리가 거의 없습니다",
            $"처음 10초 평균 {db:0}dB. 마이크 음소거·연결을 확인하세요.", ToolTipIcon.Warning);
    }

    public void SaveSettings()
    {
        try { Settings.Save(); }
        catch (Exception ex) { Log.Error("설정 저장 실패", ex); }
    }

    // ───────── 수업표 ─────────

    public void ReloadSchedule()
    {
        if (_reloading) return;
        _reloading = true;
        Task.Run(() =>
        {
            var drive = DriveLocator.Find(Settings);
            var sched = Schedule.Load(drive);
            return (drive, sched);
        }).ContinueWith(t =>
        {
            _main.BeginInvoke(() =>
            {
                _reloading = false;
                if (t.IsFaulted) { Log.Error("수업표 다시 읽기 실패", t.Exception?.GetBaseException()); return; }
                var (drive, sched) = t.Result;
                if (drive != DriveFolder) Log.Info($"저장 폴더: {drive ?? "(못 찾음)"}");
                DriveFolder = drive;
                if (_fakeClass != null)
                {
                    sched ??= new Schedule();
                    sched.Classes.Add(_fakeClass);
                    sched.Classes.Sort((a, b) => a.Start.CompareTo(b.Start));
                }
                Schedule = sched;
                if (_main.Visible) _main.FillSchedule();
                UpdateTray();
                CheckAlerts();
            });
        });
    }

    // ───────── 녹음 ─────────

    /// <summary>창·트레이·알림 창에서 녹음 시작. 이미 녹음 중이면 물어본 뒤 정지·저장하고 새로 시작한다.</summary>
    public void StartRecording(ClassInfo? cls, bool confirmSwitch = true)
    {
        if (Controller.IsRecording && confirmSwitch)
        {
            var target = cls?.Label ?? "수업 없이 녹음";
            var r = MessageBox.Show(_main.Visible ? _main : null,
                $"지금 녹음 중입니다({Controller.CurrentLabel}).\n\n지금 녹음을 정지·저장하고\n「{target}」 녹음을 새로 시작할까요?",
                "열매똑똑 녹음", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
            if (r != DialogResult.Yes) return;
        }
        // 아직 시작 30분 전보다 이른 수업을 고르면 한 번 묻는다(다른 날 수업 이름으로 잘못 저장되는 것을 막음).
        if (cls != null && DateTimeOffset.Now < cls.Start - TimeSpan.FromMinutes(30))
        {
            var a = MessageBox.Show(_main.Visible ? _main : null,
                $"「{cls.Org}」 수업은 {cls.Start:M월 d일 HH:mm}에 시작합니다. 아직 시작 전입니다.\n\n" +
                $"[예] 이 수업 이름으로 녹음 ({FileNamer.Clean(cls.Org)}_{cls.Start:yyyyMMdd_HHmm})\n" +
                "[아니요] 수업 없이 녹음 (녹음_날짜_시각)\n[취소] 녹음하지 않음",
                "열매똑똑 녹음 — 시작 전인 수업", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
            if (a == DialogResult.Cancel) return;
            if (a == DialogResult.No) cls = null;
            else Log.Info($"시작 전인 수업으로 녹음(사용자 확인): {cls.Label}");
        }
        if (cls != null) _alerted.Add(AlertKey(cls));
        if (Controller.Start(cls)) ShowMain();
    }

    public void StopRecording()
    {
        if (!Controller.IsRecording) return;
        using var dlg = new StopDialog(Controller.CurrentLabel, Controller.Elapsed, TestMode && !FakeDrive);
        dlg.ShowDialog(_main.Visible ? _main : null);
        if (dlg.Choice == StopChoice.KeepRecording || !Controller.IsRecording) return;
        bool hold = dlg.Choice == StopChoice.StopKeepLocal;
        var session = Controller.Current;
        OpenSaveProgress(willUpload: !hold && (!TestMode || FakeDrive));
        Controller.Stop(hold, showProgress: true);
        PlanResumeOffer(session);
    }

    // ───────── 저장 진행 창 ─────────

    /// <summary>저장 진행 막대를 기존 창의 파형 자리에 보여 준다.</summary>
    private void OpenSaveProgress(bool willUpload)
    {
        _main.BeginSave(willUpload);
        ShowMain();
    }

    /// <summary>「올리지 않음」으로 둔 녹음을 지금 올린다.</summary>
    public void UploadHeldNow()
    {
        if (Finalizer.HeldItems().Count == 0) return;
        OpenSaveProgress(willUpload: true);
        Controller.UploadHeld();
    }

    // ───────── 정지 10분 뒤 「이어서 녹음」 ─────────

    private (string ClassId, DateTimeOffset ClassStart, DateTimeOffset Due)? _resumeOffer;

    private TimeSpan ResumeOfferDelay =>
        TestMode && Environment.GetCommandLineArgs().Contains("--quick-resume") ? TimeSpan.FromSeconds(15) : TimeSpan.FromMinutes(10);

    /// <summary>
    /// 수업 끝 시각보다 일찍 정지했으면(쉬는 시간에 일시 정지 대신 정지를 누른 경우) 10분 뒤 「이어서 녹음」 창을 띄울 준비를 한다.
    /// 10분 뒤가 수업 끝 5분 전 이후라면(보통 끝나서 정지한 경우) 띄우지 않는다.
    /// </summary>
    private void PlanResumeOffer(RecordingSession? s)
    {
        _resumeOffer = null;
        if (s?.ClassId == null || s.ClassStart is not { } start || s.ClassEnd is not { } end) return;
        var due = DateTimeOffset.Now + ResumeOfferDelay;
        if (DateTimeOffset.Now < start) return; // 수업이 아직 시작 전이면 띄우지 않는다
        if (due >= end - TimeSpan.FromMinutes(5)) return;
        _resumeOffer = (s.ClassId, start, due);
        Log.Info($"[{s.Id}] 수업 끝({end:HH:mm}) 전에 정지 → {due:HH:mm:ss}에 「이어서 녹음」 알림 예정");
    }

    private void CheckResumeOffer()
    {
        if (_resumeOffer is not { } o || DateTimeOffset.Now < o.Due) return;
        _resumeOffer = null;
        if (Controller.IsRecording || Exiting) return; // 이미 다시 녹음 중
        var cls = Schedule?.Classes.FirstOrDefault(c => c.Id == o.ClassId && c.Start == o.ClassStart);
        if (cls == null || DateTimeOffset.Now < cls.Start || DateTimeOffset.Now >= cls.End - TimeSpan.FromMinutes(5)) return;

        Log.Info($"「이어서 녹음」 알림 창: {cls.Label}");
        _alert?.Close();
        _alert = new AlertForm(
            "열매똑똑 녹음 — 이어서 녹음할까요?",
            $"녹음을 정지한 지 {(int)ResumeOfferDelay.TotalMinutes}분 지났습니다.\n{cls.Label} 수업 시간이 아직 남았습니다.",
            $"🎙️ 이어서 녹음 — {cls.Org}",
            "누르면 새 파일(이름 뒤에 _2)로 녹음합니다. 수업이 끝났으면 아래 버튼을 누르세요.\n다음부터 쉬는 시간에는 「⏸ 일시 정지」를 누르면 파일 하나로 이어집니다.",
            () => StartRecording(cls, confirmSwitch: false),
            closeText: "수업 끝났어요");
        _alert.FormClosed += (_, _) => _alert = null;
        _alert.Show();
    }

    /// <summary>쉬는 시간: 일시 정지 ↔ 다시 녹음</summary>
    public void TogglePause()
    {
        if (!Controller.IsRecording) return;
        if (Controller.IsPaused)
        {
            Controller.Resume();
            _pauseReminded = 0;
        }
        else
        {
            Controller.Pause();
            _pauseReminded = 0;
            _tray.ShowBalloonTip(4000, "일시 정지했습니다",
                "쉬는 시간 동안은 녹음되지 않습니다. 다시 시작할 때 트레이 아이콘이나 창의 「▶ 다시 녹음」을 누르세요.", ToolTipIcon.Info);
        }
    }

    private int _pauseReminded;

    /// <summary>「수업 바뀜 표시」(창 버튼·트레이 메뉴·Ctrl+Alt+M). 녹음 중이 아니면 아무것도 하지 않는다.</summary>
    public void AddMark()
    {
        var r = Controller.AddMark();
        if (r is not { } m) return;
        _tray.ShowBalloonTip(3000, "수업 바뀜을 표시했습니다",
            $"{m.At:HH:mm:ss} ({m.Count}번째). 녹음은 그대로 이어집니다.", ToolTipIcon.Info);
        _main.RefreshRecording();
    }

    /// <summary>일시 정지를 잊고 강의를 다시 시작하는 일을 막기 위해 10분, 20분… 마다 알린다.</summary>
    private void CheckPauseReminder()
    {
        if (!Controller.IsPaused || Controller.PausedSince is not { } since) return;
        int minutes = (int)(DateTime.Now - since).TotalMinutes;
        int due = minutes / 10; // 10분마다 1회
        if (due <= _pauseReminded) return;
        _pauseReminded = due;
        Log.Info($"[{Controller.Current?.Id}] 일시 정지 {minutes}분째 알림");
        _alert?.Close();
        _alert = new AlertForm(
            "열매똑똑 녹음 — 일시 정지 중입니다",
            $"⏸ 일시 정지한 지 {minutes}분 지났습니다.\n{Controller.CurrentLabel}",
            "▶ 다시 녹음",
            "강의를 다시 시작했다면 눌러 주세요. 같은 파일에 이어서 녹음됩니다.",
            () => { if (Controller.IsPaused) TogglePause(); },
            closeText: "아직 쉬는 중");
        _alert.FormClosed += (_, _) => _alert = null;
        _alert.Show();
    }

    private void OnChanged()
    {
        if (!Controller.IsRecording) _lowInputAlert?.Close(); // 녹음이 끝났으면 입력 없음 경고 창은 의미 없음
        _main.RefreshRecording();
        if (_main.Visible) _main.FillSchedule();
        UpdateTray();
    }

    private void ShowNotice(string title, string message, bool warning)
    {
        _tray.ShowBalloonTip(6000, title, message, warning ? ToolTipIcon.Warning : ToolTipIcon.Info);
        if (warning && !Exiting) ShowMain();
    }

    // ───────── 알림 창 ─────────

    private static string AlertKey(ClassInfo c) => c.Id + "|" + c.StartText;

    private void CheckAlerts()
    {
        var s = Schedule;
        if (s == null || Exiting) return;
        var now = DateTimeOffset.Now;
        foreach (var c in s.Classes)
        {
            if (now < c.Start - AlertBefore || now > c.Start + AlertLateUntil || now > c.End) continue;
            var key = AlertKey(c);
            if (_alerted.Contains(key)) continue;
            _alerted.Add(key);
            if (Controller.Current?.ClassId == c.Id) continue; // 이미 이 수업을 녹음 중
            ShowAlert(c);
            break;
        }
    }

    private void ShowAlert(ClassInfo c)
    {
        Log.Info($"수업 알림 창: {c.Label}");
        _alert?.Close();
        _alert = AlertForm.ForClass(c, Controller.IsRecording, cls => StartRecording(cls, confirmSwitch: false));
        _alert.FormClosed += (_, _) => _alert = null;
        _alert.Show();
    }

    // ───────── 트레이 ─────────

    private string? _lastCloudText;

    /// <summary>구글 업로드 안내가 바뀌는 순간에만 창·트레이 문구를 바꾼다</summary>
    private void OnCloudChanged()
    {
        UpdateShutdownBlock();
        var text = Cloud.Status()?.Text;
        if (text == _lastCloudText) return;
        _lastCloudText = text;
        OnChanged();
    }

    /// <summary>
    /// 저장·업로드가 끝나기 전에 노트북을 끄려고 하면 윈도우 종료 화면에 까닭을 띄우고 기다리게 한다.
    /// 녹음 중에는 막지 않는다: 종료 신호가 오면 녹음을 이미 안전하게 닫았기 때문(다음에 켤 때 마무리).
    /// </summary>
    public void UpdateShutdownBlock()
    {
        string? why = null;
        if (Controller is { IsRecording: false } && Cloud != null && !Exiting)
        {
            if (Controller.IsFinalizing) why = "녹음을 저장하는 중입니다(1분 안팎). 「취소」를 누르고 「구글 드라이브에 올라갔습니다」 알림이 뜬 뒤 꺼 주세요.";
            else if (Cloud.ShouldKeepOn) why = "녹음을 구글로 올리는 중입니다(보통 2~3분). 「취소」를 누르고 「구글 드라이브에 올라갔습니다」 알림이 뜬 뒤 꺼 주세요.";
        }
        _main.SetShutdownBlock(why);
    }

    private void Tick()
    {
        _seconds++;
        if (_seconds % 2 == 0) Cloud.Poll();
        _main.UpdateSaveCloud();
        OnCloudChanged(); // 시간이 지나 바뀌는 안내(3분·10분·20분)
        if (_seconds % 10 == 0) CheckAlerts();
        if (_seconds % 10 == 5) CheckPauseReminder();
        CheckResumeOffer();
        if (_seconds % 10 == 1)
        {
            try { _pendingCount = Finalizer.Pending().Count; } catch { }
            CheckDriveApp();
            if (!Controller.IsFinalizing) CheckOrphans(prompt: false);
        }
        // 수업표: 5분마다, 못 읽었으면 1분마다 (Drive 데스크톱이 늦게 켜지는 경우)
        if (_seconds % (Schedule == null || DriveFolder == null ? 60 : 300) == 0) ReloadSchedule();
        if (_seconds % 600 == 300 && _pendingCount > 0 && !TestMode) Controller.RetryPendingUploads(announce: false);
        if (_seconds % 86400 == 0) { try { Finalizer.CleanupOld(DateTimeOffset.Now); } catch { } }

        UpdateTray();

        if (_exitWhenIdle && !Controller.IsFinalizing) DoExit();
    }

    private void CheckDriveApp()
    {
        // 시험 모드 --drive-app-off: Drive 데스크톱이 꺼진 것처럼 흉내 낸다(경고 화면 확인용)
        bool running = !(TestMode && Environment.GetCommandLineArgs().Contains("--drive-app-off")) && DriveLocator.DesktopRunning();
        if (running == DriveAppRunning) return;
        DriveAppRunning = running;
        if (running) { Log.Info("Drive 데스크톱이 다시 켜졌습니다."); return; }
        Log.Warn("Drive 데스크톱(GoogleDriveFS)이 꺼져 있습니다. 녹음이 구글 서버로 올라가지 않습니다.");
        _tray.ShowBalloonTip(8000, "Drive 데스크톱이 꺼져 있습니다",
            "녹음은 드라이브 폴더에 들어가지만 구글로는 올라가지 않아 호야가 받지 못합니다. 시작 메뉴에서 「Google Drive」를 켜 주세요.",
            ToolTipIcon.Warning);
    }

    private bool ScheduleStale => Schedule == null || Schedule.IsStale(DateTimeOffset.Now);

    private void UpdateTray()
    {
        bool rec = Controller.IsRecording;
        bool warn = ScheduleStale || DriveFolder == null || !DriveAppRunning || _pendingCount > 0 || _orphanCount > 0;
        bool paused = rec && Controller.IsPaused;
        _tray.Icon = TrayIcons.Get(rec, warn, paused);

        string text;
        if (paused)
        {
            var t = Controller.Elapsed;
            text = $"⏸ 일시 정지 중 (녹음 {(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00})\n두 번 눌러 창 열기 → 「▶ 다시 녹음」";
        }
        else if (rec)
        {
            var t = Controller.Elapsed;
            text = $"● 녹음 중 {(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}\n{Controller.CurrentLabel}";
        }
        else text = Controller.IsFinalizing ? "열매똑똑 녹음 — 저장하는 중"
            : Cloud.ShouldKeepOn ? "열매똑똑 녹음 — ⏳ 구글로 올리는 중, 노트북을 끄지 마세요"
            : "열매똑똑 녹음 — 대기 중";
        if (ScheduleStale) text += "\n⚠ 수업표 오래됨";
        if (DriveFolder == null) text += "\n⚠ 저장 폴더 못 찾음";
        if (!DriveAppRunning) text += "\n⚠ Drive 데스크톱 꺼짐";
        if (_pendingCount > 0) text += $"\n⚠ 못 올린 녹음 {_pendingCount}개";
        if (_orphanCount > 0) text += $"\n⚠ 정리 안 된 녹음 {_orphanCount}개";
        _tray.Text = text.Length > 127 ? text[..127] : text;
    }

    private void BuildMenu()
    {
        _menu.Items.Clear();
        var now = DateTimeOffset.Now;

        if (Controller.IsRecording)
        {
            var t = Controller.Elapsed;
            var head = Controller.IsPaused ? "⏸ 일시 정지 중" : "● 녹음 중";
            _menu.Items.Add(new ToolStripMenuItem($"{head} {(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00} — {Controller.CurrentLabel}") { Enabled = false });
        }
        else
        {
            _menu.Items.Add(new ToolStripMenuItem(Controller.IsFinalizing ? "저장하는 중…" : "대기 중") { Enabled = false });
        }

        if (Schedule == null)
            _menu.Items.Add(new ToolStripMenuItem("⚠ 수업표 오래됨 (읽지 못함)") { Enabled = false });
        else if (Schedule.IsStale(now))
            _menu.Items.Add(new ToolStripMenuItem($"⚠ 수업표 오래됨 ({Schedule.Generated:M/d HH:mm} 기준)") { Enabled = false });
        if (DriveFolder == null)
            _menu.Items.Add(new ToolStripMenuItem("⚠ 저장 폴더를 찾지 못함") { Enabled = false });
        if (!DriveAppRunning)
            _menu.Items.Add(new ToolStripMenuItem("⚠ Drive 데스크톱 꺼짐 — 구글로 올라가지 않음 (Google Drive를 켜 주세요)") { Enabled = false });
        if (_orphanCount > 0)
            _menu.Items.Add($"⚠ 정리 안 된 녹음 {_orphanCount}개 — 지금 마무리", null, (_, _) => FinalizeOrphansNow());
        if (_pendingCount > 0)
            _menu.Items.Add($"⚠ 못 올린 녹음 {_pendingCount}개 — 다시 올리기", null, (_, _) => Controller.RetryPendingUploads(announce: true));
        int held = 0;
        try { held = Finalizer.HeldItems().Count; } catch { }
        if (held > 0 && !Controller.IsFinalizing)
            _menu.Items.Add($"💻 올리지 않고 둔 녹음 {held}개 — 드라이브에 올리기", null, (_, _) => UploadHeldNow());

        _menu.Items.Add(new ToolStripSeparator());

        if (Controller.IsRecording)
        {
            _menu.Items.Add("◆ 수업 바뀜 표시 (Ctrl+Alt+M)", null, (_, _) => AddMark());
            _menu.Items.Add(Controller.IsPaused ? "▶ 다시 녹음 (일시 정지 풀기)" : "⏸ 일시 정지 (쉬는 시간)", null, (_, _) => TogglePause());
            _menu.Items.Add("■ 녹음 정지", null, (_, _) => StopRecording());
        }
        else
            _menu.Items.Add("수업 없이 바로 녹음", null, (_, _) => StartRecording(null));

        var upcoming = Schedule?.Upcoming(now).Where(c => c.Start.Date <= now.Date.AddDays(1)).ToList() ?? new();
        var sub = new ToolStripMenuItem("수업으로 녹음 (오늘·내일)");
        foreach (var c in upcoming)
        {
            var cls = c;
            var label = (c.Start.Date == now.Date ? "오늘 " : "내일 ") + c.Label;
            var item = new ToolStripMenuItem(label, null, (_, _) => StartRecording(cls));
            if (Controller.Current?.ClassId == c.Id) { item.Checked = true; item.Enabled = false; }
            sub.DropDownItems.Add(item);
        }
        if (upcoming.Count == 0) sub.DropDownItems.Add(new ToolStripMenuItem("(오늘·내일 수업 없음)") { Enabled = false });
        _menu.Items.Add(sub);

        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add("창 열기", null, (_, _) => ShowMain());
        _menu.Items.Add("수업표 다시 읽기", null, (_, _) => ReloadSchedule());
        _menu.Items.Add("끝내기", null, (_, _) => RequestExit());
    }

    public void ShowMain()
    {
        if (!_main.Visible) _main.Show();
        if (_main.WindowState == FormWindowState.Minimized) _main.WindowState = FormWindowState.Normal;
        _main.Activate();
        _main.BringToFront();
    }

    // ───────── 끝내기 ─────────

    private void RequestExit()
    {
        if (Controller.IsRecording)
        {
            var r = MessageBox.Show("녹음 중입니다. 녹음을 정지·저장하고 앱을 끝낼까요?", "열매똑똑 녹음",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (r != DialogResult.Yes) return;
            Controller.Stop();
        }
        else
        {
            var r = MessageBox.Show("앱을 끝낼까요?\n끝내면 수업 알림 창이 뜨지 않습니다.", "열매똑똑 녹음",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
            if (r != DialogResult.Yes) return;
        }

        if (Controller.IsFinalizing)
        {
            _tray.ShowBalloonTip(4000, "열매똑똑 녹음", "저장이 끝나면 앱이 꺼집니다.", ToolTipIcon.Info);
            _exitWhenIdle = true;
            return;
        }
        DoExit();
    }

    private void DoExit()
    {
        Exiting = true;
        Log.Info("앱 끝냄");
        _tick.Stop();
        _alert?.Close();
        Microsoft.Win32.SystemEvents.SessionEnding -= OnSessionEnding;
        Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _tray.Visible = false;
        _tray.Dispose();
        _main.Close();
        ExitThread();
    }

    /// <summary>다른 곳에서 exe를 또 실행했을 때 → 이미 떠 있는 앱의 창을 보여 준다.</summary>
    public void OnSecondInstance() => _main.BeginInvoke(ShowMain);
}
