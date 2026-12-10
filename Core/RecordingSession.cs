using System.Text.Json;

namespace YeolmaeRecorder.Core;

/// <summary>
/// 녹음 한 건의 정보. 녹음을 시작하자마자 WAV 옆에 .json으로 저장해 두므로,
/// 앱이 죽어도 다시 켰을 때 어떤 수업의 녹음이었는지 알 수 있다.
/// </summary>
public sealed class RecordingSession
{
    public string Id { get; set; } = "";
    public DateTimeOffset StartedAt { get; set; }
    public string DeviceName { get; set; } = "";

    // 수업표에서 고른(또는 맞춘) 수업. 없으면 null → 「녹음_」 이름
    public string? ClassId { get; set; }
    public string? Org { get; set; }
    public DateTimeOffset? ClassStart { get; set; }
    public DateTimeOffset? ClassEnd { get; set; }

    public string WavPath => Path.Combine(AppPaths.Recording, $"rec_{Id}.wav");
    public string JsonPath => Path.Combine(AppPaths.Recording, $"rec_{Id}.json");

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static RecordingSession New(DateTimeOffset now, string deviceName) => new()
    {
        Id = now.ToString("yyyyMMdd_HHmmss"),
        StartedAt = now,
        DeviceName = deviceName,
    };

    public void Save()
    {
        var tmp = JsonPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOpts));
        File.Move(tmp, JsonPath, overwrite: true);
    }

    public static RecordingSession Load(string jsonPath) =>
        JsonSerializer.Deserialize<RecordingSession>(File.ReadAllText(jsonPath), JsonOpts)
        ?? throw new InvalidDataException($"세션 파일을 읽을 수 없습니다: {jsonPath}");
}
