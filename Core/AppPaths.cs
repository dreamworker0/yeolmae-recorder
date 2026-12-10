namespace YeolmaeRecorder.Core;

/// <summary>앱이 쓰는 로컬 폴더들. 모두 exe 옆 data 폴더 아래에 둔다.</summary>
public static class AppPaths
{
    public static string Root { get; } = Path.Combine(AppContext.BaseDirectory, "data");

    /// <summary>녹음 중인 WAV와 세션 정보(.json). 정리가 끝나면 비워진다.</summary>
    public static string Recording => Ensure(Path.Combine(Root, "recording"));

    /// <summary>완성된 m4a 로컬 원본(7일 보관).</summary>
    public static string Archive => Ensure(Path.Combine(Root, "archive"));

    public static string Logs => Ensure(Path.Combine(Root, "logs"));

    public static string SettingsFile => Path.Combine(Ensure(Root), "settings.json");

    private static string Ensure(string dir)
    {
        Directory.CreateDirectory(dir);
        return dir;
    }
}
