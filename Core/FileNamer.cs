namespace YeolmaeRecorder.Core;

/// <summary>
/// 파일 이름 규칙.
///   수업이 정해짐 → 「기관_YYYYMMDD_HHMM.m4a」(HHMM = 수업표의 시작 시각)
///   수업 없음     → 「녹음_YYYYMMDD_HHMM.m4a」(실제 녹음 시작 시각)
///   같은 이름이 있으면 _2, _3 … (덮어쓰지 않는다)
/// </summary>
public static class FileNamer
{
    public static string BaseName(RecordingSession s)
    {
        if (!string.IsNullOrWhiteSpace(s.Org) && s.ClassStart is { } cs)
            return $"{Clean(s.Org!)}_{cs:yyyyMMdd}_{cs:HHmm}";
        var t = s.StartedAt.ToLocalTime();
        return $"녹음_{t:yyyyMMdd}_{t:HHmm}";
    }

    /// <summary>
    /// 아직 아무 데도 없는 이름(.m4a 포함)을 고른다.
    /// 살피는 곳: 로컬 보관 폴더, 드라이브 저장 폴더와 처리완료 폴더들(읽기만).
    /// </summary>
    public static string UniqueFileName(string baseName, string? driveFolder)
    {
        var dirs = new List<string> { AppPaths.Archive };
        if (driveFolder != null) dirs.AddRange(DriveLocator.NameCheckFolders(driveFolder));

        for (int n = 1; ; n++)
        {
            var name = n == 1 ? $"{baseName}.m4a" : $"{baseName}_{n}.m4a";
            if (!dirs.Any(d => File.Exists(Path.Combine(d, name)))) return name;
        }
    }

    public static string Clean(string org)
    {
        var bad = Path.GetInvalidFileNameChars();
        var chars = org.Trim().Select(c => bad.Contains(c) ? '_' : c).ToArray();
        return new string(chars);
    }
}
