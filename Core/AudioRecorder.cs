using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace YeolmaeRecorder.Core;

/// <summary>
/// WASAPI로 마이크를 받아 16비트 모노 WAV로 쓴다. 5초마다 디스크에 확정한다.
/// 마이크가 주는 형식(보통 48kHz float, 2~4채널)을 그대로 받아 채널 평균으로 모노로 만든다.
/// </summary>
public sealed class AudioRecorder : IDisposable
{
    private static readonly Guid SubtypeFloat = new("00000003-0000-0010-8000-00aa00389b71");
    private static readonly TimeSpan CommitEvery = TimeSpan.FromSeconds(5);

    private WasapiCapture? _capture;
    private CrashSafeWavWriter? _wav;
    private readonly Stopwatch _sinceCommit = new();
    private readonly ManualResetEventSlim _stopped = new(false);
    private volatile bool _stopRequested;
    private int _peak; // 0..32767, UI가 읽으면서 0으로 되돌린다
    private byte[] _mono = Array.Empty<byte>();

    private int _channels, _bytesPerSample;
    private bool _isFloat;

    public int SampleRate { get; private set; }
    public string SourceFormat { get; private set; } = "";
    public TimeSpan Duration => _wav?.Duration ?? TimeSpan.Zero;
    public bool IsRecording { get; private set; }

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

        // NAudio는 생성 시점의 SynchronizationContext로 RecordingStopped를 보낸다.
        // UI 스레드가 Stop()에서 기다리는 동안 교착되지 않게, 컨텍스트 없이 만든다.
        var prev = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try
        {
            _capture = new WasapiCapture(device, useEventSync: true, audioBufferMillisecondsLength: 100);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(prev);
        }

        var wf = _capture.WaveFormat;
        _channels = wf.Channels;
        _bytesPerSample = wf.BitsPerSample / 8;
        _isFloat = wf.Encoding == WaveFormatEncoding.IeeeFloat
                   || (wf is WaveFormatExtensible ext && ext.SubFormat == SubtypeFloat);
        SampleRate = wf.SampleRate;
        SourceFormat = $"{wf.SampleRate}Hz {wf.BitsPerSample}bit {(_isFloat ? "float" : "pcm")} {wf.Channels}ch";

        if (!_isFloat && _bytesPerSample is not (2 or 3 or 4))
            throw new NotSupportedException($"지원하지 않는 마이크 형식: {SourceFormat}");

        _wav = new CrashSafeWavWriter(wavPath, SampleRate);
        _stopRequested = false;
        _stopped.Reset();
        _capture.DataAvailable += OnData;
        _capture.RecordingStopped += OnStopped;
        _sinceCommit.Restart();
        _capture.StartRecording();
        IsRecording = true;
    }

    /// <summary>마지막으로 읽은 뒤 가장 큰 입력 크기(0~1).</summary>
    public float ReadPeakAndReset() => Interlocked.Exchange(ref _peak, 0) / 32767f;

    private void OnData(object? sender, WaveInEventArgs e)
    {
        try
        {
            int frameBytes = _channels * _bytesPerSample;
            int frames = e.BytesRecorded / frameBytes;
            if (frames == 0) return;
            if (_mono.Length < frames * 2) _mono = new byte[frames * 2];

            var src = e.Buffer;
            int max = 0;
            for (int f = 0; f < frames; f++)
            {
                int baseIdx = f * frameBytes;
                double sum = 0;
                for (int c = 0; c < _channels; c++)
                    sum += ReadSample(src, baseIdx + c * _bytesPerSample);
                double v = sum / _channels;
                int s = (int)Math.Round(Math.Clamp(v, -1.0, 1.0) * 32767);
                _mono[f * 2] = (byte)s;
                _mono[f * 2 + 1] = (byte)(s >> 8);
                int a = Math.Abs(s);
                if (a > max) max = a;
            }

            // 일시 정지 중에는 마이크는 계속 열어 두고(다시 열다 실패할 위험 없음) 파일에만 쓰지 않는다.
            if (!_paused) _wav!.Write(_mono, 0, frames * 2);

            int cur;
            do
            {
                cur = Volatile.Read(ref _peak);
                if (max <= cur) break;
            } while (Interlocked.CompareExchange(ref _peak, max, cur) != cur);

            if (_sinceCommit.Elapsed >= CommitEvery)
            {
                _wav!.Commit();
                _sinceCommit.Restart();
            }
        }
        catch (Exception ex)
        {
            Log.Error("녹음 데이터를 쓰는 중 오류", ex);
            try { _capture?.StopRecording(); } catch { }
            ThreadPool.QueueUserWorkItem(_ => UnexpectedStop?.Invoke(ex));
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

    private void OnStopped(object? sender, StoppedEventArgs e)
    {
        _stopped.Set();
        if (!_stopRequested)
        {
            Log.Warn($"녹음이 예기치 않게 멈췄습니다: {e.Exception?.Message ?? "원인 모름"}");
            ThreadPool.QueueUserWorkItem(_ => UnexpectedStop?.Invoke(e.Exception));
        }
    }

    /// <summary>녹음을 멈추고 WAV를 닫는다(마지막 확정 포함).</summary>
    public void Stop()
    {
        if (_capture == null) return;
        _stopRequested = true;
        try { _capture.StopRecording(); } catch { }
        if (!_stopped.Wait(TimeSpan.FromSeconds(5)))
            Log.Warn("녹음 장치가 5초 안에 멈추지 않았습니다. 그대로 닫습니다.");

        _capture.DataAvailable -= OnData;
        _capture.RecordingStopped -= OnStopped;
        _capture.Dispose();
        _capture = null;
        _wav?.Dispose();
        IsRecording = false;
    }

    public void Dispose()
    {
        Stop();
        _wav = null;
        _stopped.Dispose();
    }
}
