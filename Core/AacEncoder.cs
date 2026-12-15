using NAudio.MediaFoundation;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace YeolmaeRecorder.Core;

/// <summary>WAV → m4a(AAC, 모노, 48kHz). 윈도우에 들어 있는 Media Foundation AAC 인코더를 쓴다.</summary>
/// <summary>변환 때 잰 값. 예전 16비트 WAV는 모두 null.</summary>
/// <param name="GainDb">파일 전체에 곱한 배율</param>
/// <param name="PeakDb">배율을 곱하기 전 원래 소리의 최대값(dBFS, float라 0을 넘을 수 있음)</param>
/// <param name="RmsDb">배율을 곱하기 전 원래 소리 전체의 평균 크기(RMS, dBFS)</param>
/// <param name="Seconds">녹음(WAV) 길이, 초</param>
public readonly record struct EncodeLevels(double? GainDb, double? PeakDb, double? RmsDb, double Seconds = 0);

public static class AacEncoder
{
    /// <summary>
    /// 96kbps 모노. 2시간에 약 86MB(요구: 100MB 이하). 이 노트북 인코더는 48/64/96/128kbps를 제공한다.
    /// </summary>
    public const int BitRate = 96000;

    /// <summary>
    /// float WAV의 최대치를 이 값(−3dBFS)에 맞춘다(작으면 키우고 크면 줄인다).
    /// 0.3.3까지는 −1dBFS였는데, AAC로 압축했다 풀면 큰 소리가 약 1dB 더 튀어나와 −0.01dBFS까지 닿은 파일이 있었다(12/15).
    /// 2dB 여유를 두어 m4a를 풀었을 때도 잘리지(클리핑) 않게 한다.
    /// </summary>
    private const float PeakTarget = 0.708f;

    /// <summary>키우는 배율의 한도(+40dB). 거의 무음인 파일의 잡음만 크게 키우지 않게.</summary>
    private const float MaxGain = 100f;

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
    ///
    /// float WAV: 먼저 끝까지 읽어 최대치를 재고, 최대치가 −3dBFS가 되도록 파일 전체에 같은 배율을 곱한다.
    /// (구간마다 다른 배율을 쓰는 자동 음량 조절이 아니다. 가까운 소리와 먼 소리의 크기 차이는 그대로다.)
    /// </summary>
    /// <param name="comment">있으면 m4a에 encoder·comment 태그를 넣는다. 인자는 변환 때 잰 값.</param>
    public static TimeSpan Encode(string wavPath, string m4aPath, Action<double>? progress = null, Func<EncodeLevels, string>? comment = null)
    {
        EnsureStarted();
        var tmp = m4aPath + ".tmp.mp4"; // 싱크 라이터는 확장자로 컨테이너를 고른다
        if (File.Exists(tmp)) File.Delete(tmp);

        TimeSpan wavLength;
        var levels = new EncodeLevels(null, null, null);
        double seconds = 0;
        using (var reader = new WaveFileReader(wavPath))
        {
            wavLength = reader.TotalTime;
            seconds = wavLength.TotalSeconds;
            bool isFloat = reader.WaveFormat.Encoding == WaveFormatEncoding.IeeeFloat;
            const double scanShare = 0.2; // 진행률: 최대치 재기 0~20%, 변환 20~100%

            IWaveProvider pcm16;
            if (isFloat)
            {
                var (peak, rms) = ScanLevels(reader, f => progress?.Invoke(f * scanShare));
                float gain = peak > 0 ? Math.Min(MaxGain, PeakTarget / peak) : 1f;
                levels = new EncodeLevels(Round1(gain), Round1(peak), Round1(rms));
                Log.Info($"변환: 최대치 {Db(peak)}dBFS, 평균 {Db((float)rms)}dBFS → 파일 전체 고정 배율 {Db(gain)}dB");
                reader.Position = 0;
                ISampleProvider sp = reader.ToSampleProvider();
                if (gain != 1f) sp = new VolumeSampleProvider(sp) { Volume = gain };
                pcm16 = new SampleToWaveProvider16(sp);
            }
            else pcm16 = reader; // 예전 버전의 16비트 WAV

            IWaveProvider src = progress == null
                ? pcm16
                : new CountingProvider(pcm16, (long)(reader.Length / reader.WaveFormat.BlockAlign) * 2,
                    f => progress(isFloat ? scanShare + f * (1 - scanShare) : f));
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

        if (comment != null)
        {
            var text = comment(levels with { Seconds = seconds });
            try
            {
                if (Mp4Tags.Write(tmp, AppInfo.Tag, text)) Log.Info($"태그: {text}");
                else Log.Warn("m4a 구조가 예상과 달라 태그를 넣지 않았습니다(소리는 정상).");
            }
            catch (Exception ex) { Log.Warn($"태그를 넣지 못했습니다(소리는 정상): {ex.Message}"); }
        }

        // 태그를 넣은 뒤의 파일로 길이를 확인한다(태그 때문에 파일이 상했으면 여기서 걸린다).
        TimeSpan outLength;
        using (var check = new MediaFoundationReader(tmp))
            outLength = check.TotalTime;

        if (Math.Abs((outLength - wavLength).TotalSeconds) > 2)
            throw new InvalidDataException($"변환 길이가 맞지 않습니다. 원본 {wavLength}, 결과 {outLength}");

        File.Move(tmp, m4aPath, overwrite: false);
        progress?.Invoke(1.0);
        return outLength;
    }

    private static string Db(float v) => v <= 0 ? "-inf" : (20 * Math.Log10(v)).ToString("0.0");

    /// <summary>배율(선형) → dB, 소수 첫째 자리. 0이면 −∞.</summary>
    private static double Round1(double v) => v <= 0 ? double.NegativeInfinity : Math.Round(20 * Math.Log10(v), 1);

    /// <summary>float WAV 전체의 |값| 최대치와 RMS</summary>
    private static (float Peak, double Rms) ScanLevels(WaveFileReader reader, Action<double> report)
    {
        var sp = reader.ToSampleProvider();
        var buf = new float[48000];
        float peak = 0;
        double sumSq = 0;
        long count = 0;
        long total = Math.Max(1, reader.Length), lastTick = 0;
        int n;
        while ((n = sp.Read(buf, 0, buf.Length)) > 0)
        {
            for (int i = 0; i < n; i++)
            {
                float a = Math.Abs(buf[i]);
                if (float.IsNaN(a)) continue;
                if (a > peak) peak = a;
                sumSq += (double)a * a;
            }
            count += n;
            long now = Environment.TickCount64;
            if (now - lastTick >= 100)
            {
                lastTick = now;
                report(Math.Min(1.0, (double)reader.Position / total));
            }
        }
        return (peak, count > 0 ? Math.Sqrt(sumSq / count) : 0);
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
