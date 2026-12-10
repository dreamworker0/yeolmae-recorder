using NAudio.CoreAudioApi;

namespace YeolmaeRecorder.Core;

public sealed record MicInfo(string Id, string Name);

/// <summary>윈도우에 연결된 마이크 목록과 기본 마이크.</summary>
public static class MicDevices
{
    public static List<MicInfo> List()
    {
        using var en = new MMDeviceEnumerator();
        return en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active)
                 .Select(d => new MicInfo(d.ID, d.FriendlyName))
                 .ToList();
    }

    /// <summary>
    /// 설정에 저장된 마이크를 찾고, 없으면(뽑혔거나 처음) 내장 마이크 → 윈도우 기본 마이크 순서로 고른다.
    /// </summary>
    public static MMDevice Resolve(string? preferredId)
    {
        var en = new MMDeviceEnumerator();
        var active = en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).ToList();
        if (active.Count == 0) throw new InvalidOperationException("연결된 마이크가 없습니다.");

        if (!string.IsNullOrEmpty(preferredId))
        {
            var hit = active.FirstOrDefault(d => d.ID == preferredId);
            if (hit != null) return hit;
        }

        var builtIn = active.FirstOrDefault(d =>
            d.FriendlyName.Contains("마이크 배열") || d.FriendlyName.Contains("Microphone Array", StringComparison.OrdinalIgnoreCase));
        if (builtIn != null) return builtIn;

        try { return en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console); }
        catch { return active[0]; }
    }
}
