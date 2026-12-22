using YeolmaeRecorder.Core;

namespace YeolmaeRecorder.App;

/// <summary>
/// 드라이브 폴더에 복사한 녹음이 구글 서버까지 올라가는지 지켜본다.
/// 복사 10초 뒤 노트북을 꺼서 못 올라간 일이 두 번 있었다(12/17, 12/22).
/// </summary>
public sealed class CloudWatch
{
    /// <summary>드라이브 번호를 읽을 수 없을 때 시간으로만 안내하는 길이</summary>
    private static readonly TimeSpan Grace = TimeSpan.FromMinutes(3);
    /// <summary>이보다 오래 걸리면 뭔가 막힌 것: 더는 종료를 막지 않고 확인을 부탁한다</summary>
    private static readonly TimeSpan Stuck = TimeSpan.FromMinutes(20);

    private sealed class Entry
    {
        public required ArchiveItem Item;
        public CloudState State = CloudState.NotReady;
        public DateTime Since = DateTime.Now;
        public bool Announced;
    }

    private readonly Control _ui;
    private readonly Dictionary<string, Entry> _entries = new();
    private readonly Func<bool> _driveRunning;
    private readonly HashSet<string> _done = new();
    private bool _busy, _online = true, _stuckTold;
    private DateTime? _doneAt;

    /// <summary>인터넷 연결 확인(시험 때 바꿔 끼움)</summary>
    public Func<bool> Online { get; set; } = DriveSync.Online;

    /// <summary>안내할 내용이 바뀜(UI 스레드)</summary>
    public event Action? Changed;
    /// <summary>알림(제목, 내용, 경고 여부)</summary>
    public event Action<string, string, bool>? Notice;

    public CloudWatch(Control ui, Func<bool> driveRunning) { _ui = ui; _driveRunning = driveRunning; }

    private List<Entry> Active => _entries.Values.Where(e =>
        e.State == CloudState.Uploading || (e.State == CloudState.Unknown && DateTime.Now - e.Since < Grace)).ToList();

    private bool IsStuck(List<Entry> a) => a.Count > 0 && a.All(e => DateTime.Now - e.Since > Stuck);

    /// <summary>지금 노트북을 끄면 녹음이 구글에 못 올라간다(기다리면 올라가는 상황일 때만)</summary>
    public bool ShouldKeepOn { get { var a = Active; return a.Count > 0 && _online && _driveRunning() && !IsStuck(a); } }

    public enum Step { Uploading, Waiting, Done, Unconfirmed }

    /// <summary>저장 화면의 「③ 구글에 올리기」 막대에 보일 상태</summary>
    public (Step Step, string Text) BarFor(string fileName)
    {
        var a = Active;
        if (a.Count > 0)
        {
            if (!_driveRunning()) return (Step.Waiting, "Drive 데스크톱이 꺼져 있음");
            if (!_online) return (Step.Waiting, "인터넷 연결을 기다리는 중");
            if (IsStuck(a)) return (Step.Waiting, "20분 넘게 걸림 — 확인 필요");
            var t = DateTime.Now - a.Min(e => e.Since);
            return (Step.Uploading, $"올리는 중… {(int)t.TotalMinutes}분 {t.Seconds:00}초째 (아직 끄지 마세요)");
        }
        if (_done.Contains(fileName)) return (Step.Done, "✔ 다 올라감 — 이제 꺼도 됩니다");
        return _entries.ContainsKey(fileName) ? (Step.Uploading, "확인하는 중…") : (Step.Unconfirmed, "확인하지 못함 — 드라이브 아이콘을 봐 주세요");
    }

    /// <summary>창 아래에 보여 줄 말. 없으면 null. Level: 0 다 됨, 1 기다림, 2 확인 필요</summary>
    public (string Text, int Level)? Status()
    {
        var a = Active;
        if (a.Count > 0)
        {
            if (!_driveRunning()) return ("⚠ Drive 데스크톱이 꺼져 있어 녹음이 구글로 올라가지 않습니다. 시작 메뉴에서 「Google Drive」를 켜 주세요.", 2);
            if (!_online) return ("📶 인터넷이 연결되어 있지 않습니다. 녹음은 노트북에 안전하게 있고, 인터넷이 연결되면 구글로 올라갑니다.", 2);
            if (IsStuck(a)) return ("⚠ 20분이 지나도 녹음이 구글로 다 올라가지 않았습니다. 작업 표시줄의 구글 드라이브 아이콘을 눌러 확인해 주세요.", 2);
            if (a.All(e => e.State == CloudState.Unknown))
                return ($"⏳ 녹음을 구글로 올리는 중입니다. {a.Max(e => e.Since) + Grace:HH:mm}까지는 노트북을 끄거나 덮지 마세요.", 1);
            var n = a.Count > 1 ? $" {a.Count}개를" : "을";
            return ($"⏳ 녹음{n} 구글로 올리는 중입니다. 다 올라가면 알려 드립니다. 그때까지 노트북을 끄거나 덮지 마세요.", 1);
        }
        if (_doneAt is { } d && DateTime.Now - d < TimeSpan.FromMinutes(10))
            return ($"✔ 녹음이 구글 드라이브에 올라갔습니다({d:HH:mm}). 이제 노트북을 꺼도 됩니다.", 0);
        return null;
    }

    /// <summary>보관함에서 아직 구글 도착을 확인하지 못한 녹음을 찾아 지켜본다. 켤 때와 드라이브에 복사한 뒤에 부른다.</summary>
    public void Rescan()
    {
        List<ArchiveItem> items;
        try { items = ArchiveItem.All(); } catch (Exception ex) { Log.Error("구글 업로드 확인 목록을 읽지 못함", ex); return; }
        foreach (var i in items)
        {
            if (!i.Uploaded || i.DrivePath == null || i.CloudDoneAt != null || _entries.ContainsKey(i.FileName)) continue;
            // 번호를 못 읽는 옛 파일은 복사한 때부터 3분만 안내한다
            _entries[i.FileName] = new Entry { Item = i };
        }
        Poll();
    }

    /// <summary>2초마다 부른다. 드라이브 폴더 읽기는 멈출 수 있어 뒤에서 한다.</summary>
    public void Poll()
    {
        if (_busy || _entries.Count == 0) return;
        _busy = true;
        var paths = _entries.ToDictionary(p => p.Key, p => p.Value.Item.DrivePath!);
        Task.Run(() => (Online: Online(), States: paths.ToDictionary(p => p.Key, p => DriveSync.Check(p.Value))))
            .ContinueWith(t => { try { _ui.BeginInvoke(() => { _busy = false; if (t.IsCompletedSuccessfully) Apply(t.Result.Online, t.Result.States); }); } catch (InvalidOperationException) { } });
    }

    private void Apply(bool online, Dictionary<string, CloudState> states)
    {
        if (online && !_online) foreach (var e in _entries.Values) e.Since = DateTime.Now; // 막힘 시간은 인터넷이 된 때부터
        _online = online;
        int finished = 0;
        foreach (var (name, state) in states)
        {
            if (!_entries.TryGetValue(name, out var e)) continue;
            if (state == CloudState.Uploading && !e.Announced) { e.Announced = true; Log.Info($"구글로 올라가는 중: {name}{(online ? "" : " (인터넷 연결 없음)")}"); }
            e.State = state;
            if (state == CloudState.Done)
            {
                _entries.Remove(name);
                _done.Add(name);
                e.Item.CloudDoneAt = DateTimeOffset.Now;
                try { if (File.Exists(e.Item.StatePath)) e.Item.Save(); } catch (Exception ex) { Log.Error($"구글 도착 기록 실패: {name}", ex); }
                if (e.Announced) { finished++; Log.Info($"구글 서버에 올라감 확인: {name} ({(DateTime.Now - e.Since).TotalSeconds:0}초)"); }
            }
            else if (state == CloudState.Unknown && DateTimeOffset.Now - (e.Item.UploadedAt ?? DateTimeOffset.MinValue) > Grace)
                _entries.Remove(name);
        }
        var active = Active;
        if (finished > 0 && active.Count == 0)
        {
            _doneAt = DateTime.Now;
            _stuckTold = false;
            Notice?.Invoke("✔ 구글 드라이브에 올라갔습니다", "녹음이 구글 서버까지 올라간 것을 확인했습니다. 이제 노트북을 꺼도 됩니다.", false);
        }
        if (!_stuckTold && online && IsStuck(active))
        {
            _stuckTold = true;
            Log.Warn("20분이 지나도 구글로 다 올라가지 않음: " + string.Join(", ", active.Select(e => e.Item.FileName)));
            Notice?.Invoke("녹음이 아직 구글로 올라가지 않았습니다", "20분이 지났습니다. 작업 표시줄의 구글 드라이브 아이콘을 눌러 확인해 주세요. 녹음은 노트북에 있습니다.", true);
        }
        Changed?.Invoke();
    }
}
