using NAudio.MediaFoundation;
using NAudio.Wave;

namespace YeolmaeRecorder.Core;

/// <summary>WAV → m4a(AAC, 모노). 윈도우에 들어 있는 Media Foundation AAC 인코더를 쓴다.</summary>
public static class AacEncoder
{
    /// <summary>
    /// 64kbps 모노. 2시간에 약 58MB(요구: 100MB 이하). 이 노트북 인코더는 48/64/96/128kbps를 제공한다.
    /// </summary>
    public const int BitRate = 64000;

    private static bool _started;
    private static readonly object Gate = new();

    private static void EnsureStarted()
    {
        lock (Gate)
        {
            if (_started) return;
            MediaFoundationApi.Startup();
            _started = true;
        }
    }

    /// <summary>이 PC 인코더가 모노 입력에 대해 제공하는 비트레이트(kbps).</summary>
    public static string DescribeAvailable(int sampleRate)
    {
        EnsureStarted();
        var list = MediaFoundationEncoder.GetOutputMediaTypes(AudioSubtypes.MFAudioFormat_AAC)
            .Where(m => m.SampleRate == sampleRate && m.ChannelCount == 1)
            .Select(m => m.AverageBytesPerSecond * 8 / 1000)
            .Distinct().OrderBy(x => x);
        return string.Join(", ", list);
    }

    /// <summary>
    /// 임시 .mp4로 만든 뒤 길이를 확인하고 최종 경로로 이름을 바꾼다.
    /// 반쯤 만들어진 m4a가 남지 않게 하려는 것이다. 만든 m4a의 길이를 돌려준다.
    /// </summary>
    public static TimeSpan Encode(string wavPath, string m4aPath, Action<double>? progress = null)
    {
        EnsureStarted();
        var tmp = m4aPath + ".tmp.mp4"; // 싱크 라이터는 확장자로 컨테이너를 고른다
        if (File.Exists(tmp)) File.Delete(tmp);

        TimeSpan wavLength;
        using (var reader = new WaveFileReader(wavPath))
        {
            wavLength = reader.TotalTime;
            IWaveProvider src = progress == null ? reader : new CountingProvider(reader, reader.Length, progress);
            MediaFoundationResampler? resampler = null;
            if (reader.WaveFormat.SampleRate is not (44100 or 48000))
            {
                // AAC 인코더는 44.1/48kHz만 받는다
                resampler = new MediaFoundationResampler(src, new WaveFormat(48000, 16, 1)) { ResamplerQuality = 60 };
                src = resampler;
            }
            try
            {
                MediaFoundationEncoder.EncodeToAac(src, tmp, BitRate);
            }
            finally
            {
                resampler?.Dispose();
            }
        }

        TimeSpan outLength;
        using (var check = new MediaFoundationReader(tmp))
            outLength = check.TotalTime;

        if (Math.Abs((outLength - wavLength).TotalSeconds) > 2)
            throw new InvalidDataException($"변환 길이가 맞지 않습니다. 원본 {wavLength}, 결과 {outLength}");

        File.Move(tmp, m4aPath, overwrite: false);
        progress?.Invoke(1.0);
        return outLength;
    }

    /// <summary>인코더가 원본을 얼마나 읽었는지 세어 진행률(0~1)을 알린다.</summary>
    private sealed class CountingProvider : IWaveProvider
    {
        private readonly IWaveProvider _src;
        private readonly long _total;
        private readonly Action<double> _report;
        private long _done;
        private long _lastTick;

        public CountingProvider(IWaveProvider src, long total, Action<double> report)
        {
            _src = src;
            _total = Math.Max(1, total);
            _report = report;
        }

        public WaveFormat WaveFormat => _src.WaveFormat;

        public int Read(byte[] buffer, int offset, int count)
        {
            int n = _src.Read(buffer, offset, count);
            _done += n;
            long now = Environment.TickCount64;
            if (now - _lastTick >= 100)
            {
                _lastTick = now;
                _report(Math.Min(0.99, (double)_done / _total));
            }
            return n;
        }
    }
}
