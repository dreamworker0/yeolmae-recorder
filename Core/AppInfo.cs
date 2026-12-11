using System.Reflection;

namespace YeolmaeRecorder.Core;

public static class AppInfo
{
    /// <summary>앱 버전(예: 0.3.2). 빌드 해시(+…)는 뺀다.</summary>
    public static string Version { get; } =
        (typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
         ?? typeof(AppInfo).Assembly.GetName().Version?.ToString(3) ?? "?").Split('+')[0];

    /// <summary>m4a encoder 태그·comment 맨 앞에 쓰는 이름</summary>
    public static string Tag => $"yeolmae-rec {Version}";
}
