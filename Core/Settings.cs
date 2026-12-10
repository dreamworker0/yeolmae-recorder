using System.Text.Json;

namespace YeolmaeRecorder.Core;

/// <summary>사용자가 고른 값만 저장한다. 비어 있으면 자동으로 찾는다.</summary>
public sealed class Settings
{
    /// <summary>녹음에 쓸 마이크 ID. 비면 내장 마이크.</summary>
    public string? MicId { get; set; }

    /// <summary>사용자가 직접 고른 저장 폴더(0.열매똑똑작업). 비면 드라이브 문자를 돌며 찾는다.</summary>
    public string? DriveFolder { get; set; }

    /// <summary>윈도우를 켤 때 자동 실행(기본 켬).</summary>
    public bool AutoStart { get; set; } = true;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static Settings Load()
    {
        try
        {
            if (File.Exists(AppPaths.SettingsFile))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(AppPaths.SettingsFile), JsonOpts) ?? new();
        }
        catch (Exception ex)
        {
            Log.Error("설정 파일을 읽지 못해 기본값을 씁니다", ex);
        }
        return new();
    }

    public void Save()
    {
        var tmp = AppPaths.SettingsFile + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOpts));
        File.Move(tmp, AppPaths.SettingsFile, overwrite: true);
    }
}
