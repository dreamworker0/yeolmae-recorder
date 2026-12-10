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
    public DateTimeOffset? UploadedAt { get; set; }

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
            var outLen = AacEncoder.Encode(s.WavPath, local, f => progress?.Report(new(name, "encode", f)));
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
