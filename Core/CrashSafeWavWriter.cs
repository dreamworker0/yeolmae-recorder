using System.Text;

namespace YeolmaeRecorder.Core;

/// <summary>
/// 16비트 모노 PCM WAV 기록기. Commit()마다 헤더 길이를 고치고 디스크까지 내려 쓴다(Flush(true)).
/// 앱이 죽거나 전원이 나가도 마지막 Commit까지의 소리는 정상 WAV로 남는다.
/// 그 뒤에 쓰인 조각은 RepairHeader()가 파일 길이를 기준으로 살린다.
/// </summary>
public sealed class CrashSafeWavWriter : IDisposable
{
    private const int HeaderSize = 44;
    private readonly FileStream _fs;
    private long _dataBytes;

    public int SampleRate { get; }
    public long DataBytes => _dataBytes;
    public TimeSpan Duration => TimeSpan.FromSeconds(_dataBytes / 2.0 / SampleRate);

    public CrashSafeWavWriter(string path, int sampleRate)
    {
        SampleRate = sampleRate;
        _fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 1 << 16);
        WriteHeader(_fs, sampleRate, 0);
        _fs.Flush(true);
    }

    public void Write(byte[] buffer, int offset, int count)
    {
        _fs.Write(buffer, offset, count);
        _dataBytes += count;
    }

    /// <summary>헤더를 현재 길이로 고치고 OS 캐시를 거쳐 디스크까지 기록한다.</summary>
    public void Commit()
    {
        var end = _fs.Position;
        _fs.Seek(0, SeekOrigin.Begin);
        WriteHeader(_fs, SampleRate, _dataBytes);
        _fs.Seek(end, SeekOrigin.Begin);
        _fs.Flush(true);
    }

    public void Dispose()
    {
        try { Commit(); } catch { /* 이미 닫혔거나 디스크 오류 */ }
        _fs.Dispose();
    }

    private static void WriteHeader(Stream s, int sampleRate, long dataBytes)
    {
        const short channels = 1, bits = 16;
        short blockAlign = (short)(channels * bits / 8);
        var w = new BinaryWriter(s, Encoding.ASCII, leaveOpen: true);
        w.Write(Encoding.ASCII.GetBytes("RIFF"));
        w.Write((uint)Math.Min(uint.MaxValue, 36 + dataBytes));
        w.Write(Encoding.ASCII.GetBytes("WAVE"));
        w.Write(Encoding.ASCII.GetBytes("fmt "));
        w.Write(16);
        w.Write((short)1); // PCM
        w.Write(channels);
        w.Write(sampleRate);
        w.Write(sampleRate * blockAlign);
        w.Write(blockAlign);
        w.Write(bits);
        w.Write(Encoding.ASCII.GetBytes("data"));
        w.Write((uint)Math.Min(uint.MaxValue - 36, dataBytes));
        w.Flush();
    }

    /// <summary>
    /// 강제 종료로 헤더 길이가 실제와 다른 WAV를 고친다. 반쯤 쓰인 마지막 샘플은 잘라 낸다.
    /// 고친 뒤의 소리 길이를 돌려준다.
    /// </summary>
    public static TimeSpan RepairHeader(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        if (fs.Length < HeaderSize) throw new InvalidDataException("WAV 헤더보다 짧은 파일입니다.");

        var br = new BinaryReader(fs, Encoding.ASCII, leaveOpen: true);
        fs.Seek(24, SeekOrigin.Begin);
        int sampleRate = br.ReadInt32();
        if (sampleRate < 8000 || sampleRate > 192000) throw new InvalidDataException($"샘플레이트가 이상합니다: {sampleRate}");

        long data = fs.Length - HeaderSize;
        if (data % 2 != 0)
        {
            data -= 1;
            fs.SetLength(HeaderSize + data);
        }
        fs.Seek(0, SeekOrigin.Begin);
        WriteHeader(fs, sampleRate, data);
        fs.Flush(true);
        return TimeSpan.FromSeconds(data / 2.0 / sampleRate);
    }
}
