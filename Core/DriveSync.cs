using System.Runtime.InteropServices;

namespace YeolmaeRecorder.Core;

/// <summary>드라이브 폴더에 복사한 파일이 구글 서버까지 올라갔는지</summary>
public enum CloudState
{
    /// <summary>드라이브 폴더 자체를 못 읽음(Drive 데스크톱이 아직 안 켜짐 등) → 나중에 다시 본다</summary>
    NotReady,
    /// <summary>파일은 있는데 드라이브 번호를 알 수 없음(Drive 데스크톱 판이 다르거나 드라이브가 아닌 폴더)</summary>
    Unknown,
    /// <summary>아직 구글 서버에 없음(번호가 local-로 시작)</summary>
    Uploading,
    /// <summary>구글 서버에 올라감(진짜 번호가 붙음, 또는 받는 쪽이 벌써 다른 폴더로 옮김)</summary>
    Done,
}

/// <summary>
/// Drive 데스크톱은 파일마다 「user.drive.id」라는 숨은 스트림에 드라이브 번호를 보여 준다.
/// 올라가기 전에는 local-171386 같은 임시 번호이고, 내용까지 다 올라가면 진짜 번호로 바뀐다
/// (2026-12-22에 재 봄: 10KB 7초, 20MB 66초). 공식 문서에 없는 기능이라, 못 읽으면 시간으로만 안내한다.
/// </summary>
public static class DriveSync
{
    public static CloudState Check(string drivePath)
    {
        try
        {
            if (!Directory.Exists(Path.GetDirectoryName(drivePath))) return CloudState.NotReady;
            if (!File.Exists(drivePath)) return CloudState.Done;
        }
        catch { return CloudState.NotReady; }
        try
        {
            using var fs = new FileStream(drivePath + ":user.drive.id", FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var sr = new StreamReader(fs);
            return FromId(sr.ReadToEnd());
        }
        catch { return CloudState.Unknown; }
    }

    public static CloudState FromId(string? id)
    {
        id = id?.Trim('\0', ' ', '\r', '\n');
        if (string.IsNullOrEmpty(id)) return CloudState.Unknown;
        return id.StartsWith("local", StringComparison.OrdinalIgnoreCase) ? CloudState.Uploading : CloudState.Done;
    }

    /// <summary>인터넷에 연결되어 있는지(윈도우의 판단). 알 수 없으면 연결된 것으로 본다.</summary>
    public static bool Online()
    {
        object? nlm = null;
        try
        {
            var t = Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B"));
            if (t == null) return true;
            nlm = Activator.CreateInstance(t);
            return (bool)((dynamic)nlm!).IsConnectedToInternet;
        }
        catch { return true; }
        finally { if (nlm != null) try { Marshal.FinalReleaseComObject(nlm); } catch { } }
    }
}
