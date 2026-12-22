using System.Text.Json;

namespace YeolmaeRecorder.Core;

/// <summary>로컬 보관 m4a 한 건의 상태. archive\이름.m4a 옆에 이름.m4a.state.json으로 둔다.</summary>
public sealed class ArchiveItem
{
    public string FileName { get; set; } = "";
    public string SessionId { get; set; } = "";
    public DateTimeOffset EncodedAt { get; set; }
    public long Size { get; set; }
    public bool Uploaded { get; set; }
    /// <summary>시험 모드: 드라이브에 올리지 않는다(다시 올리기 대상 아님).</summary>
    public bool LocalOnly { get; set; }
    /// <summary>정지할 때 「드라이브에 올리지 않음」을 골랐다. 자동으로 다시 올리지 않고, 지우지도 않는다.</summary>
    public bool Held { get; set; }
    public string? DrivePath { get; set; }
    /// <summary>드라이브 폴더(G:)에 복사한 때. 구글 서버 도착은 CloudDoneAt</summary>
    public DateTimeOffset? UploadedAt { get; set; }
    /// <summary>구글 서버까지 올라간 것을 확인한 때(0.3.6부터). 모르면 null</summary>
    public DateTimeOffset? CloudDoneAt { get; set; }

    public string LocalPath => Path.Combine(AppPaths.Archive, FileName);
    public string StatePath => LocalPath + ".state.json";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public void Save()
    {
        var tmp = StatePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOpts));
        File.Move(tmp, StatePath, overwrite: true);
    }

    public static ArchiveItem Load(string statePath) =>
        JsonSerializer.Deserialize<ArchiveItem>(File.ReadAllText(statePath), JsonOpts)
        ?? throw new InvalidDataException(statePath);

    public static List<ArchiveItem> All()
    {
        var list = new List<ArchiveItem>();
        foreach (var f in Directory.GetFiles(AppPaths.Archive, "*.m4a.state.json"))
        {
            try { list.Add(Load(f)); }
            catch (Exception ex) { Log.Error($"보관 상태 파일을 읽지 못함: {f}", ex); }
        }
        return list;
    }
}

public sealed record FinalizeResult(bool Ok, string Message, ArchiveItem? Item);

/// <summary>저장 진행 상황. Stage: encode(m4a 변환) · copy(드라이브 폴더 복사)</summary>
public sealed record FinalizeProgress(string FileName, string Stage, double Fraction);

/// <summary>
/// 녹음 마무리: WAV 헤더 확인 → 이름 정하기 → m4a 변환(로컬 보관) → 드라이브 복사 → 크기 확인.
/// 어느 단계에서 멈춰도 다음에 이어서 할 수 있게 상태를 파일로 남긴다.
/// </summary>
public static class Finalizer
{
    public static readonly TimeSpan KeepLocal = TimeSpan.FromDays(7);

    /// <summary>WAV 세션을 m4a로 만들고 드라이브에 올린다.</summary>
    public static FinalizeResult FinalizeSession(RecordingSession s, Settings settings, bool upload = true, bool hold = false, IProgress<FinalizeProgress>? progress = null)
    {
        try
        {
            if (!File.Exists(s.WavPath))
            {
                Log.Warn($"[{s.Id}] WAV가 없어 세션 정보만 지웁니다.");
                TryDelete(s.JsonPath);
                return new(false, "녹음 파일이 없습니다.", null);
            }

            var length = CrashSafeWavWriter.RepairHeader(s.WavPath);
            if (length < TimeSpan.FromSeconds(1))
            {
                Log.Warn($"[{s.Id}] 1초 미만 녹음이라 버립니다.");
                TryDelete(s.WavPath);
                TryDelete(s.JsonPath);
                return new(false, "1초보다 짧은 녹음이라 저장하지 않았습니다.", null);
            }

            var drive = DriveLocator.Find(settings);
            var name = FileNamer.UniqueFileName(FileNamer.BaseName(s), drive);
            var local = Path.Combine(AppPaths.Archive, name);

            Log.Info($"[{s.Id}] 변환 시작 → {name} (녹음 {length:hh\\:mm\\:ss})");
            progress?.Report(new(name, "encode", 0));
            var outLen = AacEncoder.Encode(s.WavPath, local, f => progress?.Report(new(name, "encode", f)), lv => DescribeForTag(s, lv));
            var item = new ArchiveItem
            {
                FileName = name,
                SessionId = s.Id,
                EncodedAt = DateTimeOffset.Now,
                Size = new FileInfo(local).Length,
                LocalOnly = !upload,
                Held = upload && hold,
            };
            item.Save();
            Log.Info($"[{s.Id}] 저장 완료: {local} ({item.Size:N0}바이트, {outLen:hh\\:mm\\:ss})");

            // m4a가 확실히 만들어졌으니 WAV를 지운다.
            TryDelete(s.WavPath);
            TryDelete(s.JsonPath);

            if (!upload)
            {
                Log.Info($"[{s.Id}] 시험 모드라 드라이브에 올리지 않습니다.");
                return new(true, $"노트북에만 저장했습니다(시험 모드): {name}", item);
            }
            if (hold)
            {
                Log.Info($"[{s.Id}] 「드라이브에 올리지 않음」을 골라 노트북에만 저장했습니다.");
                return new(true, $"노트북에만 저장했습니다(드라이브에 올리지 않음): {name}", item);
            }
            return Upload(item, settings, progress);
        }
        catch (Exception ex)
        {
            Log.Error($"[{s.Id}] 마무리 실패(WAV는 남겨 둠)", ex);
            return new(false, $"마무리하지 못했습니다: {ex.Message}", null);
        }
    }

    /// <summary>
    /// m4a comment 태그 글. 집 PC(호야)가 읽는다. 항목은 공백으로 나누고 key=value 꼴로 쓴다.
    ///   yeolmae-rec 0.3.2 mode=raw hp=80Hz gain=+18.2dB start=2026-12-14T10:01:12+09:00 pauses=1834.2s/612.0s;5400.0s/300.0s
    /// mode: raw / default(Raw 실패, 윈도우 잡음 제거 켜짐) / unknown(예전 버전이 남긴 녹음)
    /// gain: 파일 전체에 곱한 배율. none = 배율 없이 그대로(예전 16비트 WAV)
    /// pauses: 일시 정지마다 「파일 안 위치(초)/실제로 쉰 시간(초)」, 없으면 none. 쉰 시간을 모르면 ?
    /// 0.3.3부터 끝에 이어 붙임(기존 항목은 그대로):
    ///   marks=2026-12-14T15:00:12+09:00,2026-12-14T16:00:03+09:00 split=stop peak=+12.9dB rms=-38.2dB
    /// marks: 「수업 바뀜 표시」를 누른 실제 시각들(쉼표), 없으면 none
    /// split: 이 파일이 끝난 이유 stop / shutdown / error / recovered(앱이 갑자기 꺼진 뒤 다시 켜서 살림)
    /// peak, rms: 배율을 곱하기 전 원래 소리의 최대값·평균(dBFS). float 녹음이라 peak는 0을 넘을 수 있다. 모르면 none
    /// 0.3.4부터 끝에 이어 붙임:
    ///   lowinput=1200-1380,4100-4300 class=2026-12-15T13:00/15:00 clip=0 device="마이크 배열(Realtek(R) Audio)"
    /// lowinput: 입력 없음 경고 구간(파일 위치 초, 시작-끝). 없으면 none
    /// class: 녹음에 붙은 수업표 칸(날짜T시작/끝). 수업 없이 녹음했으면 none
    /// clip: 마이크 쪽 포화(잘림)로 보이는 표본 수. 모르면 none(앱이 갑자기 꺼진 녹음)
    /// device: 녹음 장치 이름. 공백이 있을 수 있어 큰따옴표로 감싸고 맨 끝에 둔다(이름 속 "는 '로 바꿈)
    /// </summary>
    public static string DescribeForTag(RecordingSession s, EncodeLevels lv)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        string Dbs(double? v) => v is not { } x ? "none"
            : double.IsNegativeInfinity(x) ? "-infdB"
            : (x >= 0 ? "+" : "") + x.ToString("0.0", inv) + "dB";
        string mode = s.Mode ?? "unknown";
        string gain = Dbs(lv.GainDb);
        string pauses = s.Pauses.Count == 0
            ? "none"
            : string.Join(";", s.Pauses.Select(p =>
                p.At.ToString("0.0", inv) + "s/" + (p.PausedSeconds is { } ps ? ps.ToString("0.0", inv) + "s" : "?")));
        string start = s.StartedAt.ToString("yyyy-MM-ddTHH:mm:sszzz", inv);
        string marks = s.Marks.Count == 0 ? "none"
            : string.Join(",", s.Marks.Select(m => m.ToLocalTime().ToString("yyyy-MM-ddTHH:mm:sszzz", inv)));
        string split = s.EndReason ?? "recovered";
        string lowinput = s.LowInputs.Count == 0 ? "none"
            : string.Join(",", s.LowInputs.Select(x =>
                $"{x.Start.ToString("0", inv)}-{(x.End ?? Math.Max(x.Start, Math.Round(lv.Seconds))).ToString("0", inv)}"));
        string cls = s.ClassStart is { } a && s.ClassEnd is { } b
            ? $"{a.ToLocalTime():yyyy-MM-dd}T{a.ToLocalTime():HH:mm}/{b.ToLocalTime():HH:mm}"
            : "none";
        string clip = s.ClipSamples is { } c ? c.ToString(inv) : "none";
        string device = "\"" + (string.IsNullOrWhiteSpace(s.DeviceName) ? "?" : s.DeviceName.Replace('"', '\'')) + "\"";
        return $"{AppInfo.Tag} mode={mode} hp={AudioRecorder.HighPassHz:0}Hz gain={gain} start={start} pauses={pauses}"
             + $" marks={marks} split={split} peak={Dbs(lv.PeakDb)} rms={Dbs(lv.RmsDb)}"
             + $" lowinput={lowinput} class={cls} clip={clip} device={device}";
    }

    /// <summary>보관된 m4a를 드라이브 저장 폴더(0.열매똑똑작업) 바로 아래로 복사하고 크기를 확인한다.</summary>
    public static FinalizeResult Upload(ArchiveItem item, Settings settings, IProgress<FinalizeProgress>? progress = null)
    {
        if (item.Held)
        {
            item.Held = false; // 직접 올리기를 눌렀다
            item.Save();
        }
        var drive = DriveLocator.Find(settings);
        if (drive == null)
        {
            Log.Warn($"드라이브 폴더를 찾지 못해 복사를 미룹니다: {item.FileName}");
            return new(false, "드라이브 폴더를 찾지 못했습니다. 설정에서 폴더를 골라 주세요. 녹음은 노트북에 저장되어 있습니다.", item);
        }

        try
        {
            var dest = Path.Combine(drive, item.FileName);
            if (File.Exists(dest))
            {
                if (new FileInfo(dest).Length == item.Size)
                {
                    // 복사 직후 앱이 꺼져 상태만 못 남긴 경우
                    return MarkUploaded(item, dest);
                }
                // 이름이 겹치는 다른 파일이 생겼다 → 새 이름으로 바꿔 올린다(덮어쓰지 않음).
                var newName = FileNamer.UniqueFileName(Path.GetFileNameWithoutExtension(item.FileName), drive);
                var oldState = item.StatePath;
                File.Move(item.LocalPath, Path.Combine(AppPaths.Archive, newName));
                item.FileName = newName;
                item.Save();
                TryDelete(oldState);
                dest = Path.Combine(drive, newName);
                Log.Warn($"드라이브에 같은 이름의 다른 파일이 있어 {newName}으로 바꿨습니다.");
            }

            for (int attempt = 1; attempt <= 3; attempt++)
            {
                try
                {
                    var name = item.FileName;
                    progress?.Report(new(name, "copy", 0));
                    CopyWithProgress(item.LocalPath, dest, f => progress?.Report(new(name, "copy", f)));
                    var got = new FileInfo(dest).Length;
                    if (got == item.Size) return MarkUploaded(item, dest);

                    Log.Warn($"복사 크기가 다릅니다({got:N0} ≠ {item.Size:N0}). 지우고 다시 복사합니다. ({attempt}/3)");
                    TryDelete(dest); // 앱이 방금 만든 불완전한 파일만 지운다
                }
                catch (IOException ex) when (attempt < 3)
                {
                    Log.Warn($"복사 중 오류, 다시 시도합니다({attempt}/3): {ex.Message}");
                    if (File.Exists(dest) && new FileInfo(dest).Length != item.Size) TryDelete(dest);
                }
                Thread.Sleep(2000);
            }
            Log.Error($"드라이브 복사 실패: {item.FileName}");
            return new(false, "드라이브로 복사하지 못했습니다. 녹음은 노트북에 저장되어 있고 나중에 다시 시도합니다.", item);
        }
        catch (Exception ex)
        {
            Log.Error($"드라이브 복사 실패: {item.FileName}", ex);
            return new(false, $"드라이브로 복사하지 못했습니다: {ex.Message}", item);
        }
    }

    /// <summary>1MB씩 복사하며 진행률을 알린다. 같은 이름이 있으면 덮어쓰지 않고 실패한다.</summary>
    private static void CopyWithProgress(string src, string dest, Action<double> report)
    {
        using var input = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
        using var output = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20);
        var buf = new byte[1 << 20];
        long total = Math.Max(1, input.Length), done = 0;
        int n;
        while ((n = input.Read(buf, 0, buf.Length)) > 0)
        {
            output.Write(buf, 0, n);
            done += n;
            report((double)done / total);
        }
        output.Flush(true);
    }

    private static FinalizeResult MarkUploaded(ArchiveItem item, string dest)
    {
        item.Uploaded = true;
        item.DrivePath = dest;
        item.UploadedAt = DateTimeOffset.Now;
        item.Save();
        Log.Info($"드라이브 복사 완료(크기 확인 {item.Size:N0}바이트): {dest}");
        return new(true, $"드라이브에 올렸습니다: {item.FileName}", item);
    }

    /// <summary>드라이브에 올라간 지 7일이 지난 로컬 원본을 지운다. 안 올라간 것은 지우지 않는다.</summary>
    public static int CleanupOld(DateTimeOffset now)
    {
        int removed = 0;
        foreach (var item in ArchiveItem.All())
        {
            var since = item.Uploaded ? item.UploadedAt : item.LocalOnly ? (DateTimeOffset?)item.EncodedAt : null;
            if (since is not { } up || now - up < KeepLocal) continue;
            // 드라이브 폴더에는 있어도 구글 서버에 아직 없으면 원본을 남겨 둔다
            if (item.Uploaded && item.CloudDoneAt == null && item.DrivePath != null
                && DriveSync.Check(item.DrivePath) is CloudState.Uploading or CloudState.NotReady) continue;
            TryDelete(item.LocalPath);
            TryDelete(item.StatePath);
            removed++;
            Log.Info($"7일 지난 로컬 원본 삭제: {item.FileName}");
        }
        return removed;
    }

    /// <summary>아직 드라이브에 안 올라간 보관 녹음(시험 모드 제외).</summary>
    public static List<ArchiveItem> Pending() =>
        ArchiveItem.All().Where(i => !i.Uploaded && !i.LocalOnly && !i.Held && File.Exists(i.LocalPath)).ToList();

    /// <summary>정지할 때 「올리지 않음」을 고른 녹음.</summary>
    public static List<ArchiveItem> HeldItems() =>
        ArchiveItem.All().Where(i => !i.Uploaded && i.Held && File.Exists(i.LocalPath)).ToList();

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) { Log.Warn($"지우지 못함: {path} ({ex.Message})"); }
    }
}
