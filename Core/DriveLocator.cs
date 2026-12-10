namespace YeolmaeRecorder.Core;

/// <summary>
/// Drive 데스크톱이 보여 주는 녹음 저장 폴더 「…\공유 드라이브\<DriveConfig.Tail>」을 찾는다.
/// (집 PC 호야가 새 녹음을 찾는 곳. 폴더 이름은 DriveConfig에서 정한다)
/// 드라이브 문자는 G:가 아닐 수 있고, 표기는 「공유 드라이브」나 「Shared drives」일 수 있다.
/// </summary>
public static class DriveLocator
{
    /// <summary>Drive 데스크톱(GoogleDriveFS)이 실행 중인지. 꺼져 있으면 드라이브 폴더에 넣어도 구글 서버로 올라가지 않는다.</summary>
    public static bool DesktopRunning()
    {
        try
        {
            var ps = System.Diagnostics.Process.GetProcessesByName("GoogleDriveFS");
            foreach (var p in ps) p.Dispose();
            return ps.Length > 0;
        }
        catch { return true; } // 확인 자체가 안 되면 경고하지 않는다
    }

    private static readonly string[] SharedNames = { "공유 드라이브", "Shared drives" };
    private static string[] Tail => DriveConfig.Tail;

    /// <summary>설정에 고른 폴더가 있으면 그것을, 없으면 모든 드라이브에서 찾은 첫 폴더(G: 우선)를 돌려준다.</summary>
    public static string? Find(Settings settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.DriveFolder) && Directory.Exists(settings.DriveFolder))
            return settings.DriveFolder;

        var found = Candidates();
        return found.FirstOrDefault(p => p.StartsWith("G:", StringComparison.OrdinalIgnoreCase))
               ?? found.FirstOrDefault();
    }

    public static List<string> Candidates()
    {
        var list = new List<string>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady) continue;
                foreach (var shared in SharedNames)
                {
                    var p = Path.Combine(new[] { d.RootDirectory.FullName, shared }.Concat(Tail).ToArray());
                    // 호야 쪽 폴더가 함께 있는 곳만 진짜로 본다(같은 이름의 다른 폴더 방지).
                    if (Directory.Exists(p) && Directory.Exists(Path.Combine(p, "호야녹음"))) list.Add(p);
                }
            }
            catch
            {
                // 연결이 끊긴 네트워크 드라이브 등은 건너뛴다.
            }
        }
        return list;
    }

    /// <summary>저장 폴더 안의 「호야녹음\schedule.json」(읽기 전용).</summary>
    public static string ScheduleFileFor(string recordingFolder) =>
        Path.Combine(recordingFolder, "호야녹음", "schedule.json");

    /// <summary>
    /// 이름 중복을 살필 폴더들(읽기만): 저장 폴더 바로 아래, 그리고 호야가 처리한 녹음이 옮겨질 수 있는 곳.
    /// </summary>
    public static IEnumerable<string> NameCheckFolders(string recordingFolder)
    {
        yield return recordingFolder;
        foreach (var sub in new[] { "처리완료", Path.Combine("열매똑똑녹음"), Path.Combine("열매똑똑녹음", "처리완료") })
        {
            var p = Path.Combine(recordingFolder, sub);
            if (Directory.Exists(p)) yield return p;
        }
    }
}
