namespace YeolmaeRecorder.Core;

/// <summary>앱이 죽거나 노트북이 꺼져 마무리되지 못한 녹음(WAV).</summary>
public sealed record OrphanRecording(RecordingSession Session, TimeSpan Length, long Bytes)
{
    public string Describe()
    {
        var s = Session;
        var what = s.Org != null && s.ClassStart is { } a && s.ClassEnd is { } b
            ? $"{s.Org} {a:HH:mm}~{b:HH:mm}"
            : "수업 없음";
        return $"{s.StartedAt.ToLocalTime():M/d HH:mm} 시작 · {what} · 녹음 {(int)Length.TotalHours:00}:{Length.Minutes:00}:{Length.Seconds:00}";
    }
}

/// <summary>data\recording 폴더에 남은 녹음을 찾는다(읽기만 함). 고치고 변환하는 일은 Finalizer가 한다.</summary>
public static class Recovery
{
    public static List<OrphanRecording> Find(string? excludeSessionId)
    {
        var list = new List<OrphanRecording>();
        foreach (var wav in Directory.GetFiles(AppPaths.Recording, "rec_*.wav"))
        {
            try
            {
                var id = Path.GetFileNameWithoutExtension(wav)["rec_".Length..];
                if (id == excludeSessionId) continue;

                var json = Path.Combine(AppPaths.Recording, $"rec_{id}.json");
                RecordingSession session;
                if (File.Exists(json))
                {
                    session = RecordingSession.Load(json);
                }
                else
                {
                    // 세션 정보가 없으면 파일 이름의 시각으로 「녹음_」 이름을 쓴다.
                    var t = DateTime.ParseExact(id, "yyyyMMdd_HHmmss", null);
                    session = new RecordingSession { Id = id, StartedAt = new DateTimeOffset(t), DeviceName = "(알 수 없음)" };
                }

                long bytes = new FileInfo(wav).Length;
                var (rate, bps) = ReadInfo(wav);
                var length = TimeSpan.FromSeconds((double)Math.Max(0, bytes - 44) / bps / rate);
                list.Add(new OrphanRecording(session, length, bytes));
            }
            catch (Exception ex)
            {
                Log.Error($"남은 녹음을 읽지 못함: {wav}", ex);
            }
        }

        // WAV 없이 세션 정보만 남은 것(시작 직후 실패)은 조용히 정리
        foreach (var json in Directory.GetFiles(AppPaths.Recording, "rec_*.json"))
        {
            var id = Path.GetFileNameWithoutExtension(json)["rec_".Length..];
            if (id == excludeSessionId) continue;
            if (!File.Exists(Path.Combine(AppPaths.Recording, $"rec_{id}.wav")))
            {
                try { File.Delete(json); Log.Info($"WAV 없는 세션 정보 정리: {Path.GetFileName(json)}"); } catch { }
            }
        }
        return list.OrderBy(o => o.Session.StartedAt).ToList();
    }

    /// <summary>샘플레이트와 샘플 바이트 수(예전 16비트 = 2, 지금 float = 4). 헤더가 이상하면 48kHz float로 본다.</summary>
    private static (int Rate, int Bps) ReadInfo(string wav)
    {
        using var fs = new FileStream(wav, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        try
        {
            var (rate, bps, _) = CrashSafeWavWriter.ReadInfo(fs);
            return (rate, bps);
        }
        catch { return (48000, 4); }
    }
}
