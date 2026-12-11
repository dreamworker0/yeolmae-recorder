using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace YeolmaeRecorder.Core;

/// <summary>
/// 마이크를 Raw(처리 안 된) 모드로 받아 32비트 float 모노 WAV로 쓴다. 5초마다 디스크에 확정한다.
///
/// 들어온 소리에 하는 일은 아래 셋뿐이고, 모두 시간에 따라 바뀌지 않는 고정 처리다.
///   1) 채널 평균으로 모노 만들기
///   2) 80Hz 아래 자르기(2차 고역 통과). Raw 신호에는 직류·초저음 흔들림이 매우 크게 들어 있어서 필요하다.
///      말소리 대역(100Hz 이상)은 건드리지 않는다.
///   3) Raw 모드일 때 윈도우 입력 볼륨의 +dB 증폭(100% = +20dB)만큼 되돌리기(고정 배율).
/// 잡음 제거·자동 음량 조절·무음 잘라내기는 하지 않는다. 녹음 길이 = 실제 경과 시간(일시 정지 제외).
/// float으로 저장하므로 녹음 중에는 소리가 찌그러지지(클리핑) 않는다.
///
/// 화면 막대(ReadPeakAndReset)는 말소리 대역(300Hz 이상)만 따로 재서 보여 준다.
/// Raw 신호의 바탕 소리는 80~250Hz 웅웅거림이 대부분이라, 그대로 보여 주면 작은 목소리가 막대에 안 보인다.
/// 이것은 화면 표시용 계산일 뿐 파일에는 영향이 없다.
/// </summary>
public sealed class AudioRecorder : IDisposable
{
    private static readonly Guid SubtypeFloat = new("00000003-0000-0010-8000-00aa00389b71");
    private static readonly TimeSpan CommitEvery = TimeSpan.FromSeconds(5);
    public const double HighPassHz = 80;

    private RawWasapiCapture? _capture;
    private volatile CrashSafeWavWriter? _wav;
    private readonly Stopwatch _sinceCommit = new();
    private volatile bool _stopRequested;
    private int _peak; // 말소리 대역 |값| × 100000, UI가 읽으면서 0으로 되돌린다
    private float[] _mono = Array.Empty<float>();

    private int _channels, _bytesPerSample;
    private bool _isFloat;
    private float _gain = 1f;
    private Biquad _hp;
    private Biquad _meterHp1, _meterHp2; // 화면 막대용 300Hz 고역 통과(4차)
    public const double MeterBandHz = 300;

    public int SampleRate { get; private set; }
    public string SourceFormat { get; private set; } = "";
    public TimeSpan Duration => _wav?.Duration ?? TimeSpan.Zero;
    public bool IsRecording { get; private set; }

    /// <summary>Raw 모드가 적용됐는가(false면 윈도우의 잡음 제거가 켜진 채로 녹음 중)</summary>
    public bool RawApplied => _capture?.RawApplied == true;

    /// <summary>로그용 한 줄 설명: 처리 모드·고정 배율</summary>
    public string ProcessingInfo { get; private set; } = "";

    private volatile bool _paused;

    /// <summary>쉬는 시간: true면 소리를 버리고 파일에 쓰지 않는다. 같은 파일에 이어서 녹음된다.</summary>
    public bool Paused
    {
        get => _paused;
        set => _paused = value;
    }

    /// <summary>사용자가 누르지 않았는데 녹음이 멈췄을 때(마이크 뽑힘, 디스크 오류 등).</summary>
    public event Action<Exception?>? UnexpectedStop;

    public void Start(MMDevice device, string wavPath)
    {
        if (IsRecording) throw new InvalidOperationException("이미 녹음 중입니다.");

        _capture = new RawWasapiCapture(device.ID);
        _capture.DataAvailable += OnData;
        _capture.Stopped += OnStopped;
        _stopRequested = false;
        try
        {
            _capture.Start(tryRaw: true);
        }
        catch
        {
            _capture.Dispose();
            _capture = null;
            throw;
        }

        var wf = _capture.WaveFormat!;
        _channels = wf.Channels;
        _bytesPerSample = wf.BitsPerSample / 8;
        _isFloat = wf.Encoding == WaveFormatEncoding.IeeeFloat
                   || (wf is WaveFormatExtensible ext && ext.SubFormat == SubtypeFloat);
        SampleRate = wf.SampleRate;
        SourceFormat = $"{wf.SampleRate}Hz {wf.BitsPerSample}bit {(_isFloat ? "float" : "pcm")} {wf.Channels}ch";
        if (!_isFloat && _bytesPerSample is not (2 or 3 or 4))
        {
            Stop();
            throw new NotSupportedException($"지원하지 않는 마이크 형식: {SourceFormat}");
        }

        // Raw 모드에서는 윈도우 입력 볼륨의 하드웨어 증폭(+dB)이 그대로 들어온다 → 그만큼 고정 배율로 되돌린다.
        double boostDb = 0;
        if (_capture.RawApplied)
        {
            try { boostDb = Math.Max(0, device.AudioEndpointVolume.MasterVolumeLevel); }
            catch (Exception ex) { Log.Warn($"입력 볼륨(dB)을 읽지 못해 배율 1로 둡니다: {ex.Message}"); }
        }
        _gain = (float)Math.Pow(10, -boostDb / 20);
        _hp = Biquad.HighPass(SampleRate, HighPassHz);
        _meterHp1 = Biquad.HighPass(SampleRate, MeterBandHz);
        _meterHp2 = Biquad.HighPass(SampleRate, MeterBandHz);

        ProcessingInfo = _capture.RawApplied
            ? $"처리 모드 Raw(윈도우 잡음 제거·자동 음량 꺼짐) 적용됨, {HighPassHz:0}Hz 저음 컷, 볼륨 증폭 되돌림 {-boostDb:0.0}dB"
            : $"⚠ Raw 모드 실패({_capture.RawError}) → 윈도우 기본 처리(잡음 제거 등)가 켜진 채 녹음, {HighPassHz:0}Hz 저음 컷";
        if (_capture.RawApplied) Log.Info(ProcessingInfo); else Log.Warn(ProcessingInfo);

        _wav = new CrashSafeWavWriter(wavPath, SampleRate);
        _sinceCommit.Restart();
        IsRecording = true;
    }

    /// <summary>마지막으로 읽은 뒤 말소리 대역(300Hz 이상)의 가장 큰 크기(1 = 0dBFS, 넘을 수 있음). 화면 막대용.</summary>
    public float ReadPeakAndReset() => Interlocked.Exchange(ref _peak, 0) / 100000f;

    private void OnData(byte[] src, int bytesRecorded)
    {
        var wav = _wav;
        if (wav == null) return; // 시작 준비가 끝나기 전에 온 첫 조각
        try
        {
            int frameBytes = _channels * _bytesPerSample;
            int frames = bytesRecorded / frameBytes;
            if (frames == 0) return;
            if (_mono.Length < frames) _mono = new float[frames];

            float max = 0;
            for (int f = 0; f < frames; f++)
            {
                int baseIdx = f * frameBytes;
                double sum = 0;
                for (int c = 0; c < _channels; c++)
                    sum += ReadSample(src, baseIdx + c * _bytesPerSample);
                float v = (float)(_hp.Process(sum / _channels) * _gain);
                _mono[f] = v;
                float a = (float)Math.Abs(_meterHp2.Process(_meterHp1.Process(v)));
                if (a > max) max = a;
            }

            // 일시 정지 중에는 마이크는 계속 열어 두고(다시 열다 실패할 위험 없음) 파일에만 쓰지 않는다.
            if (!_paused) wav.Write(_mono, frames);

            int m = (int)Math.Min(int.MaxValue / 2, max * 100000f);
            int cur;
            do
            {
                cur = Volatile.Read(ref _peak);
                if (m <= cur) break;
            } while (Interlocked.CompareExchange(ref _peak, m, cur) != cur);

            if (_sinceCommit.Elapsed >= CommitEvery)
            {
                wav.Commit();
                _sinceCommit.Restart();
            }
        }
        catch (Exception ex)
        {
            Log.Error("녹음 데이터를 쓰는 중 오류", ex);
            _stopRequested = true; // 아래 OnStopped에서 두 번 알리지 않게
            ThreadPool.QueueUserWorkItem(_ => UnexpectedStop?.Invoke(ex));
            throw; // 캡처 스레드를 끝낸다
        }
    }

    private double ReadSample(byte[] b, int i)
    {
        if (_isFloat)
            return _bytesPerSample == 4 ? BitConverter.ToSingle(b, i) : BitConverter.ToDouble(b, i);
        return _bytesPerSample switch
        {
            2 => BitConverter.ToInt16(b, i) / 32768.0,
            3 => ((b[i] << 8 | b[i + 1] << 16 | b[i + 2] << 24) >> 8) / 8388608.0,
            _ => BitConverter.ToInt32(b, i) / 2147483648.0,
        };
    }

    private void OnStopped(Exception? ex)
    {
        if (!_stopRequested)
        {
            Log.Warn($"녹음이 예기치 않게 멈췄습니다: {ex?.Message ?? "원인 모름"}");
            ThreadPool.QueueUserWorkItem(_ => UnexpectedStop?.Invoke(ex));
        }
    }

    /// <summary>녹음을 멈추고 WAV를 닫는다(마지막 확정 포함).</summary>
    public void Stop()
    {
        if (_capture == null) return;
        _stopRequested = true;
        _capture.Stop(TimeSpan.FromSeconds(5));
        if (_capture.Discontinuities > 0)
            Log.Warn($"녹음 중 소리 조각이 {_capture.Discontinuities}번 끊겼습니다(드라이버 보고).");
        _capture.DataAvailable -= OnData;
        _capture.Stopped -= OnStopped;
        _capture.Dispose();
        _capture = null;
        _wav?.Dispose();
        IsRecording = false;
    }

    public void Dispose()
    {
        Stop();
        _wav = null;
    }

    /// <summary>2차 버터워스 필터(고정 계수)</summary>
    private struct Biquad
    {
        private double _b0, _b1, _b2, _a1, _a2, _x1, _x2, _y1, _y2;

        public static Biquad HighPass(int rate, double fc)
        {
            double w0 = 2 * Math.PI * fc / rate, alpha = Math.Sin(w0) / (2 * Math.Sqrt(0.5)), cs = Math.Cos(w0);
            double a0 = 1 + alpha;
            return new Biquad
            {
                _b0 = (1 + cs) / 2 / a0,
                _b1 = -(1 + cs) / a0,
                _b2 = (1 + cs) / 2 / a0,
                _a1 = -2 * cs / a0,
                _a2 = (1 - alpha) / a0,
            };
        }

        public double Process(double x)
        {
            double y = _b0 * x + _b1 * _x1 + _b2 * _x2 - _a1 * _y1 - _a2 * _y2;
            _x2 = _x1; _x1 = x; _y2 = _y1; _y1 = y;
            return y;
        }
    }
}
