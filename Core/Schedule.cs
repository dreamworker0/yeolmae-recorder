using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace YeolmaeRecorder.Core;

public sealed class ClassInfo
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("org")] public string Org { get; set; } = "";
    [JsonPropertyName("start")] public string StartText { get; set; } = "";
    [JsonPropertyName("end")] public string EndText { get; set; } = "";

    [JsonIgnore] public DateTimeOffset Start => Schedule.ParseTime(StartText);
    [JsonIgnore] public DateTimeOffset End => Schedule.ParseTime(EndText);

    /// <summary>「가나다복지관 17:00~19:00」</summary>
    public string Label => $"{Org} {Start:HH:mm}~{End:HH:mm}";
}

/// <summary>
/// 집 PC가 올리는 수업표(schedule.json). 읽기만 한다.
/// 드라이브에서 읽을 수 있으면 data\schedule_cache.json에 사본을 두어, 강의 현장에서 드라이브가 안 될 때도 쓴다.
/// </summary>
public sealed class Schedule
{
    public static readonly TimeSpan StaleAfter = TimeSpan.FromDays(1);
    public static readonly TimeSpan MatchBefore = TimeSpan.FromMinutes(30);

    [JsonPropertyName("version")] public int Version { get; set; }
    [JsonPropertyName("generated")] public string GeneratedText { get; set; } = "";
    [JsonPropertyName("source")] public string Source { get; set; } = "";
    [JsonPropertyName("classes")] public List<ClassInfo> Classes { get; set; } = new();

    [JsonIgnore] public DateTimeOffset? Generated =>
        DateTimeOffset.TryParse(GeneratedText, CultureInfo.InvariantCulture, DateTimeStyles.None, out var g) ? g : null;

    /// <summary>읽은 곳: "드라이브" 또는 "저장된 사본"</summary>
    [JsonIgnore] public string LoadedFrom { get; private set; } = "";

    public bool IsStale(DateTimeOffset now) => Generated is not { } g || now - g > StaleAfter;

    private static string CachePath => Path.Combine(AppPaths.Root, "schedule_cache.json");

    public static DateTimeOffset ParseTime(string s) =>
        DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.None);

    /// <summary>드라이브 → 저장된 사본 순서로 읽는다. 둘 다 안 되면 null.</summary>
    public static Schedule? Load(string? recordingFolder)
    {
        if (recordingFolder != null)
        {
            var path = DriveLocator.ScheduleFileFor(recordingFolder);
            try
            {
                if (File.Exists(path))
                {
                    string text;
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var sr = new StreamReader(fs))
                        text = sr.ReadToEnd();
                    var s = Parse(text);
                    s.LoadedFrom = "드라이브";
                    try { File.WriteAllText(CachePath, text); } catch { }
                    return s;
                }
                Log.Warn($"수업표 파일이 없습니다: {path}");
            }
            catch (Exception ex)
            {
                Log.Error("드라이브의 수업표를 읽지 못했습니다", ex);
            }
        }

        try
        {
            if (File.Exists(CachePath))
            {
                var s = Parse(File.ReadAllText(CachePath));
                s.LoadedFrom = "저장된 사본";
                return s;
            }
        }
        catch (Exception ex)
        {
            Log.Error("저장된 수업표 사본을 읽지 못했습니다", ex);
        }
        return null;
    }

    public static Schedule Parse(string json)
    {
        var s = JsonSerializer.Deserialize<Schedule>(json) ?? throw new InvalidDataException("빈 수업표");
        // 시간을 못 읽는 항목은 버린다(앱이 멈추지 않게).
        s.Classes = s.Classes.Where(c =>
        {
            try { _ = c.Start; _ = c.End; return !string.IsNullOrWhiteSpace(c.Org); }
            catch { Log.Warn($"수업표 항목을 건너뜀: {c.Org} {c.StartText}"); return false; }
        }).OrderBy(c => c.Start).ToList();
        return s;
    }

    /// <summary>
    /// 녹음 시작 시각이 [시작 30분 전, 끝] 안에 드는 수업. 여럿이면 시작 시각이 가장 가까운 수업.
    /// (예: 09~11시, 11~13시 연속 수업에서 10:50 시작 → 11시 수업)
    /// </summary>
    public ClassInfo? Match(DateTimeOffset t) => Match(Classes, t);

    public static ClassInfo? Match(IEnumerable<ClassInfo> classes, DateTimeOffset t) =>
        classes.Where(c => t >= c.Start - MatchBefore && t <= c.End)
               .OrderBy(c => Math.Abs((c.Start - t).Ticks))
               .FirstOrDefault();

    /// <summary>오늘부터 보여 줄 수업(이미 끝난 수업 제외).</summary>
    public IEnumerable<ClassInfo> Upcoming(DateTimeOffset now) => Classes.Where(c => c.End >= now);
}
