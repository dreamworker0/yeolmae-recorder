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

    /// <summary>녹음한 앱 버전(예: 0.3.2). 예전 버전이 남긴 세션은 null</summary>
    public string? AppVersion { get; set; }

    /// <summary>녹음 방식: raw(윈도우 처리 없음) / default(Raw 실패, 윈도우 잡음 제거 켜짐). 모르면 null</summary>
    public string? Mode { get; set; }

    /// <summary>일시 정지 기록. 앱이 꺼져도 남도록 누를 때마다 저장한다.</summary>
    public List<PauseMark> Pauses { get; set; } = new();

    /// <summary>「수업 바뀜 표시」를 누른 실제 시각들. 누를 때마다 저장한다.</summary>
    public List<DateTimeOffset> Marks { get; set; } = new();

    /// <summary>
    /// 이 파일이 끝난 이유: stop(사용자가 정지) / shutdown(윈도우 종료) / error(마이크 빠짐 등).
    /// null인 채 남은 세션은 앱이 갑자기 꺼진 것 → 태그에는 recovered로 쓴다.
    /// </summary>
    public string? EndReason { get; set; }

    /// <summary>입력 없음 경고 구간(파일 위치 초). End가 null이면 녹음이 끝날 때까지 이어진 것.</summary>
    public List<LowInputSpan> LowInputs { get; set; } = new();

    /// <summary>마이크 쪽 포화(잘림)로 보이는 표본 수. 정지할 때 채운다. 앱이 갑자기 꺼졌으면 null.</summary>
    public long? ClipSamples { get; set; }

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

/// <summary>
/// 일시 정지 한 번. At = 파일 안 위치(녹음 시작 기준, 일시 정지 시간을 뺀 초),
/// PausedSeconds = 실제로 쉰 시간(초). 아직 다시 녹음하지 않았으면 null.
/// </summary>
public sealed class PauseMark
{
    public double At { get; set; }
    public double? PausedSeconds { get; set; }
    public DateTimeOffset PausedAt { get; set; }
}

/// <summary>입력 없음 경고 구간(파일 위치, 초)</summary>
public sealed class LowInputSpan
{
    public double Start { get; set; }
    public double? End { get; set; }
}
