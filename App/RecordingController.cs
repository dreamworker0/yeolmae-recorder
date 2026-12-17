using NAudio.CoreAudioApi;
using YeolmaeRecorder.Core;

namespace YeolmaeRecorder.App;

/// <summary>
/// 녹음 시작·정지와 마무리(변환·드라이브 복사)를 맡는다. 창·트레이·알림 창이 모두 이것을 부른다.
/// Start/Stop은 UI 스레드에서만 부른다(절전 막기가 스레드 단위라서).
/// </summary>
public sealed class RecordingController
{
    private readonly Control _ui;
    private readonly Func<Settings> _settings;
    private readonly Func<Schedule?> _schedule;
    private readonly bool _upload;

    private AudioRecorder? _rec;
    private MMDevice? _device;
    private int _finalizing;

    public RecordingSession? Current { get; private set; }
    public bool IsRecording => _rec?.IsRecording == true;
    public bool IsFinalizing => Volatile.Read(ref _finalizing) > 0;
    public TimeSpan Elapsed => _rec?.Duration ?? TimeSpan.Zero;
    public string? DeviceName => Current?.DeviceName;

    /// <summary>상태가 바뀜(화면·트레이 갱신용)</summary>
    public event Action? Changed;

    /// <summary>사용자에게 알릴 말(제목, 내용, 경고 여부)</summary>
    public event Action<string, string, bool>? Notice;

    /// <summary>사용자가 누르지 않았는데 녹음이 멈춤(마이크 뽑힘 등). 지금까지 녹음은 저장된다.</summary>
    public event Action<RecordingSession, string>? Interrupted;

    /// <summary>저장 진행(UI 스레드). 진행 창을 띄우는 마무리에서만 온다.</summary>
    public event Action<FinalizeProgress>? SaveProgress;

    /// <summary>저장 끝(UI 스레드). 진행 창을 띄운 마무리에서만 온다.</summary>
    public event Action<FinalizeResult>? SaveDone;

    /// <summary>처음 10초 평균 입력 크기(dBFS)가 나옴(UI 스레드)</summary>
    public event Action<double>? FirstLevelMeasured;

    /// <summary>소리가 2분 넘게 거의 안 들어옴(UI 스레드). 인자 = 그 구간이 시작된 파일 위치(초)</summary>
    public event Action<double>? LowInputWarning;

    /// <summary>입력 없음 경고 뒤 소리가 다시 들어옴(UI 스레드)</summary>
    public event Action? LowInputCleared;

    /// <summary>지금 녹음의 처음 10초 평균 크기(dBFS). 아직이면 null</summary>
    public double? FirstLevelDb { get; private set; }

    /// <summary>지금 「입력 없음」 경고 중이면 그 구간이 시작된 파일 위치(초)</summary>
    public double? LowInputSince { get; private set; }

    /// <summary>
    /// 드라이브 폴더에 복사한 뒤 구글 서버로 올라갈 때까지 기다릴 시간. 앱은 드라이브 폴더 복사까지만 하고,
    /// 구글로 올리는 일은 Drive 데스크톱이 따로 한다. 복사 10초 뒤 노트북을 꺼서 안 올라간 일이 있었다(12/17).
    /// 40MB를 느린 와이파이(2Mbps)로 올려도 3분 안쪽.
    /// </summary>
    public static readonly TimeSpan DriveSyncGrace = TimeSpan.FromMinutes(3);

    /// <summary>이 시각까지는 노트북을 끄지 말라고 안내한다(마지막으로 드라이브 폴더에 복사한 때 + 3분). 없으면 null</summary>
    public DateTime? KeepOnUntil { get; private set; }

    /// <summary>지금 「끄지 마세요」 안내 중인가</summary>
    public bool KeepOnNow => KeepOnUntil is { } u && DateTime.Now < u;

    private void NoteUploaded(FinalizeResult r)
    {
        if (r.Ok && r.Item?.Uploaded == true) KeepOnUntil = DateTime.Now + DriveSyncGrace;
    }

    /// <summary>드라이브에 올린 결과를 알리는 말: 끄지 말라는 안내를 붙인다</summary>
    private string UploadMessage(FinalizeResult r) =>
        r.Ok && r.Item?.Uploaded == true && KeepOnUntil is { } u
            ? $"{r.Message}\n구글 드라이브가 구글 서버로 올리는 데 2~3분 걸립니다. {u:HH:mm}까지는 노트북을 끄지 마세요."
            : r.Message;

    /// <summary>마무리(변환·복사)는 한 번에 하나씩: 이름이 겹치지 않게.</summary>
    private static readonly SemaphoreSlim FinalizeGate = new(1, 1);

    public RecordingController(Control ui, Func<Settings> settings, Func<Schedule?> schedule, bool upload)
    {
        _ui = ui;
        _settings = settings;
        _schedule = schedule;
        _upload = upload;
    }

    public float ReadPeak() => _rec?.ReadPeakAndReset() ?? 0f;

    /// <summary>처리 안 된(Raw) 소리로 녹음 중인가. false면 윈도우 잡음 제거가 켜진 채 녹음 중.</summary>
    public bool RawApplied => _rec?.RawApplied == true;

    public bool IsPaused => _rec?.Paused == true;

    /// <summary>일시 정지를 누른 때(없으면 null)</summary>
    public DateTime? PausedSince { get; private set; }

    /// <summary>쉬는 시간: 녹음을 잠시 멈춘다. 마이크와 파일은 그대로 열어 두고 절전 막기도 유지한다.</summary>
    public void Pause()
    {
        if (_rec == null || Current == null || _rec.Paused) return;
        _rec.Paused = true;
        PausedSince = DateTime.Now;
        var at = Elapsed.TotalSeconds;
        Current.Pauses.Add(new PauseMark { At = Math.Round(at, 1), PausedAt = DateTimeOffset.Now });
        TrySaveSession(Current);
        Log.Info($"[{Current.Id}] 일시 정지 (파일 위치 {at:0.0}초, 지금까지 {Elapsed:hh\\:mm\\:ss})");
        Changed?.Invoke();
    }

    /// <summary>같은 파일에 이어서 녹음한다.</summary>
    public void Resume()
    {
        if (_rec == null || Current == null || !_rec.Paused) return;
        var rest = PausedSince is { } p ? DateTime.Now - p : TimeSpan.Zero;
        _rec.Paused = false;
        PausedSince = null;
        CloseOpenPause(Current, rest);
        Log.Info($"[{Current.Id}] 다시 녹음 (쉰 시간 {rest:hh\\:mm\\:ss})");
        Changed?.Invoke();
    }

    /// <summary>
    /// 「수업 바뀜 표시」: 지금 실제 시각을 세션에 남긴다(일시 정지 중에도). 녹음 중이 아니면 null.
    /// 돌려주는 값: (표시한 시각, 이 녹음에서 몇 번째).
    /// </summary>
    public (DateTimeOffset At, int Count)? AddMark()
    {
        var s = Current;
        if (_rec == null || s == null) return null;
        var now = DateTimeOffset.Now;
        now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerSecond)); // 초 단위로
        s.Marks.Add(now);
        TrySaveSession(s);
        Log.Info($"[{s.Id}] 수업 바뀜 표시 {s.Marks.Count}번째: {now:HH:mm:ss} (파일 위치 {Elapsed.TotalSeconds:0.0}초)");
        return (now, s.Marks.Count);
    }

    /// <summary>열려 있는(다시 녹음 전) 일시 정지에 쉰 시간을 채우고 세션을 저장한다.</summary>
    private static void CloseOpenPause(RecordingSession s, TimeSpan rest)
    {
        var open = s.Pauses.LastOrDefault(p => p.PausedSeconds == null);
        if (open == null) return;
        open.PausedSeconds = Math.Round(rest.TotalSeconds, 1);
        TrySaveSession(s);
    }

    private static void TrySaveSession(RecordingSession s)
    {
        try { s.Save(); }
        catch (Exception ex) { Log.Warn($"[{s.Id}] 세션 정보 저장 실패: {ex.Message}"); }
    }

    /// <summary>지금 녹음이 어떤 수업인지 보여 줄 말.</summary>
    public string CurrentLabel
    {
        get
        {
            var s = Current;
            if (s == null) return "";
            if (s.Org != null && s.ClassStart is { } a && s.ClassEnd is { } b)
                return $"{s.Org} {a:HH:mm}~{b:HH:mm}";
            return $"수업 없음 → {FileNamer.BaseName(s)}";
        }
    }

    /// <summary>
    /// 녹음 시작. cls가 있으면 그 수업으로, 없으면 수업표에서 [시작 30분 전, 끝]에 맞는 수업을 찾는다.
    /// 이미 녹음 중이면 먼저 정지·저장한다.
    /// </summary>
    public bool Start(ClassInfo? cls)
    {
        if (IsRecording) Stop();

        try
        {
            var settings = _settings();
            _device = MicDevices.Resolve(settings.MicId);
            var session = RecordingSession.New(DateTimeOffset.Now, _device.FriendlyName);
            cls ??= _schedule()?.Match(session.StartedAt);
            if (cls != null)
            {
                session.ClassId = cls.Id;
                session.Org = cls.Org;
                session.ClassStart = cls.Start;
                session.ClassEnd = cls.End;
            }
            session.Save();

            _rec = new AudioRecorder();
            _rec.UnexpectedStop += OnUnexpectedStop;
            FirstLevelDb = null;
            LowInputSince = null;
            var rec = _rec;
            _rec.FirstLevel += db => _ui.BeginInvoke(() =>
            {
                if (_rec != rec) return;
                FirstLevelDb = db;
                Log.Info($"[{session.Id}] 처음 {AudioRecorder.FirstLevelSeconds}초 평균 입력 {db:0.0}dBFS{(db < AudioRecorder.LowInputDb ? " — 거의 안 들어옴" : "")}");
                FirstLevelMeasured?.Invoke(db);
                Changed?.Invoke();
            });
            _rec.LowInputStarted += start => _ui.BeginInvoke(() =>
            {
                if (_rec != rec) return;
                LowInputSince = start;
                session.LowInputs.Add(new LowInputSpan { Start = Math.Round(start) });
                TrySaveSession(session);
                LowInputWarning?.Invoke(start);
                Changed?.Invoke();
            });
            _rec.LowInputEnded += (start, end) => _ui.BeginInvoke(() =>
            {
                if (_rec != rec) return;
                LowInputSince = null;
                var open = session.LowInputs.LastOrDefault(x => x.End == null);
                if (open != null) open.End = Math.Round(end);
                TrySaveSession(session);
                LowInputCleared?.Invoke();
                Changed?.Invoke();
            });
            _rec.Start(_device, session.WavPath);
            session.AppVersion = AppInfo.Version;
            session.Mode = _rec.RawApplied ? "raw" : "default";
            TrySaveSession(session);
            Current = session;
            PausedSince = null;
            PowerGuard.Hold();
            Log.Info($"[{session.Id}] 녹음 시작: {CurrentLabel} / 마이크 {_device.FriendlyName} ({_rec.SourceFormat}) / {_rec.ProcessingInfo}");
            Changed?.Invoke();
            if (!_rec.RawApplied)
                Notice?.Invoke("윈도우 잡음 제거가 켜진 채 녹음 중",
                    "이 마이크는 「처리 안 된 소리」로 열 수 없었습니다. 멀리 있는 목소리가 작게 녹음될 수 있습니다. " +
                    "설정 › 시스템 › 소리 › 입력 장치에서 「오디오 향상」을 꺼 주세요.", true);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("녹음을 시작하지 못했습니다", ex);
            CleanupRecorder();
            Notice?.Invoke("녹음을 시작하지 못했습니다", ex.Message, true);
            Changed?.Invoke();
            return false;
        }
    }

    /// <summary>정지하고 뒤에서 마무리(변환→드라이브 복사)한다. hold = 드라이브에 올리지 않고 노트북에만 저장.</summary>
    public void Stop(bool hold = false, bool showProgress = false)
    {
        var session = Current;
        if (_rec == null || session == null) return;

        var length = _rec.Duration;
        session.EndReason ??= "stop";
        session.ClipSamples = _rec.ClipSamples;
        TrySaveSession(session); // 변환 중에 앱이 꺼져도 끝난 이유가 남게
        if (PausedSince is { } ps) CloseOpenPause(session, DateTime.Now - ps); // 쉬는 중에 정지
        CleanupRecorder();
        PowerGuard.Release();
        Current = null;
        PausedSince = null;
        LowInputSince = null;
        FirstLevelDb = null;
        Log.Info($"[{session.Id}] 녹음 정지 ({length:hh\\:mm\\:ss})");
        Changed?.Invoke();
        FinalizeInBackground(session, hold, showProgress);
    }

    private void CleanupRecorder()
    {
        if (_rec != null)
        {
            _rec.UnexpectedStop -= OnUnexpectedStop;
            try { _rec.Dispose(); } catch (Exception ex) { Log.Error("녹음 장치 정리 중 오류", ex); }
            _rec = null;
        }
        _device?.Dispose();
        _device = null;
    }

    private void OnUnexpectedStop(Exception? ex)
    {
        // 캡처 스레드에서 온다 → UI 스레드로
        _ui.BeginInvoke(() =>
        {
            if (_rec == null || Current == null) return;
            var session = Current;
            session.EndReason = "error";
            Stop();
            Interrupted?.Invoke(session, ex?.Message ?? "원인 모름");
        });
    }

    /// <summary>
    /// 윈도우 종료 등으로 마무리할 시간이 없을 때: 녹음만 닫고(디스크 확정) 파일은 그대로 둔다.
    /// 다음에 앱을 켜면 「정리 안 된 녹음」으로 찾아 마무리한다.
    /// </summary>
    public void Abort(string why)
    {
        var session = Current;
        if (_rec == null || session == null) return;
        var length = _rec.Duration;
        session.EndReason = why == "윈도우 종료" ? "shutdown" : "error";
        session.ClipSamples = _rec.ClipSamples;
        TrySaveSession(session);
        if (PausedSince is { } ps) CloseOpenPause(session, DateTime.Now - ps);
        CleanupRecorder();
        PowerGuard.Release();
        Current = null;
        PausedSince = null;
        LowInputSince = null;
        FirstLevelDb = null;
        Log.Warn($"[{session.Id}] 녹음 중단({why}, {length:hh\\:mm\\:ss}) — 다음 실행 때 마무리");
    }

    /// <summary>정리 안 된 녹음들을 하나씩 마무리한다(뒤에서).</summary>
    public void FinalizeOrphans(IEnumerable<OrphanRecording> orphans)
    {
        foreach (var o in orphans)
        {
            Log.Info($"[{o.Session.Id}] 정리 안 된 녹음 마무리 시작: {o.Describe()}");
            FinalizeInBackground(o.Session);
        }
    }

    private void FinalizeInBackground(RecordingSession session, bool hold = false, bool showProgress = false)
    {
        Interlocked.Increment(ref _finalizing);
        Changed?.Invoke();
        var settings = _settings();
        // UI 스레드에서 만들어야 진행 알림이 UI 스레드로 온다.
        IProgress<FinalizeProgress>? progress = showProgress ? new Progress<FinalizeProgress>(p => SaveProgress?.Invoke(p)) : null;
        Task.Run(async () =>
            {
                await FinalizeGate.WaitAsync();
                try { return Finalizer.FinalizeSession(session, settings, _upload, hold, progress); }
                finally { FinalizeGate.Release(); }
            })
            .ContinueWith(t =>
            {
                Interlocked.Decrement(ref _finalizing);
                var r = t.IsFaulted
                    ? new FinalizeResult(false, t.Exception?.GetBaseException().Message ?? "알 수 없는 오류", null)
                    : t.Result;
                _ui.BeginInvoke(() =>
                {
                    NoteUploaded(r);
                    if (showProgress) SaveDone?.Invoke(r);
                    Notice?.Invoke(r.Ok ? "녹음 저장 완료" : "녹음 저장 확인 필요", UploadMessage(r), !r.Ok);
                    Changed?.Invoke();
                });
            });
    }

    /// <summary>「올리지 않음」으로 둔 녹음을 드라이브에 올린다(진행 창과 함께).</summary>
    public void UploadHeld()
    {
        var settings = _settings();
        IProgress<FinalizeProgress> progress = new Progress<FinalizeProgress>(p => SaveProgress?.Invoke(p));
        Interlocked.Increment(ref _finalizing);
        Changed?.Invoke();
        Task.Run(async () =>
        {
            await FinalizeGate.WaitAsync();
            try
            {
                FinalizeResult? last = null;
                foreach (var item in Finalizer.HeldItems())
                {
                    Log.Info($"올리지 않고 둔 녹음을 올립니다: {item.FileName}");
                    last = Finalizer.Upload(item, settings, progress);
                    if (!last.Ok) break;
                }
                return last ?? new FinalizeResult(true, "올릴 녹음이 없습니다.", null);
            }
            finally { FinalizeGate.Release(); }
        }).ContinueWith(t =>
        {
            Interlocked.Decrement(ref _finalizing);
            var r = t.IsFaulted ? new FinalizeResult(false, t.Exception?.GetBaseException().Message ?? "알 수 없는 오류", null) : t.Result;
            _ui.BeginInvoke(() =>
            {
                NoteUploaded(r);
                SaveDone?.Invoke(r);
                Notice?.Invoke(r.Ok ? "드라이브에 올렸습니다" : "드라이브에 못 올렸습니다", UploadMessage(r), !r.Ok);
                Changed?.Invoke();
            });
        });
    }

    /// <summary>드라이브에 아직 안 올라간 녹음을 다시 올린다(뒤에서).</summary>
    public void RetryPendingUploads(bool announce)
    {
        var settings = _settings();
        Task.Run(() =>
        {
            var results = Finalizer.Pending().Select(i => Finalizer.Upload(i, settings)).ToList();
            return results;
        }).ContinueWith(t =>
        {
            if (t.IsFaulted) return;
            var ok = t.Result.Count(r => r.Ok);
            var fail = t.Result.Count - ok;
            _ui.BeginInvoke(() =>
            {
                if (ok > 0) Notice?.Invoke("드라이브에 올렸습니다", $"밀려 있던 녹음 {ok}개를 올렸습니다.", false);
                else if (announce && fail > 0) Notice?.Invoke("아직 못 올렸습니다", $"드라이브에 못 올린 녹음 {fail}개. 드라이브 연결을 확인해 주세요.", true);
                else if (announce) Notice?.Invoke("드라이브", "올릴 녹음이 없습니다.", false);
                Changed?.Invoke();
            });
        });
    }
}
