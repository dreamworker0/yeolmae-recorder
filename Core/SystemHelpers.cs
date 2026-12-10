using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace YeolmaeRecorder.Core;

/// <summary>녹음 중 절전·화면 꺼짐·화면 보호기를 막는다. UI 스레드에서 부른다(스레드 단위로 유지됨).</summary>
public static class PowerGuard
{
    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);

    private const uint EsContinuous = 0x80000000, EsSystemRequired = 0x1, EsDisplayRequired = 0x2;

    public static void Hold()
    {
        if (SetThreadExecutionState(EsContinuous | EsSystemRequired | EsDisplayRequired) == 0)
            Log.Warn("절전 막기 설정에 실패했습니다.");
        else
            Log.Info("녹음 중 절전·화면 보호기 막기 켬");
    }

    public static void Release()
    {
        SetThreadExecutionState(EsContinuous);
        Log.Info("절전 막기 해제");
    }
}

/// <summary>윈도우 로그인 시 자동 실행(현재 사용자 Run 키).</summary>
public static class AutoStart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "YeolmaeRecorder";

    public static string Command => $"\"{Environment.ProcessPath}\" --startup";

    public static bool IsOn()
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey);
        return string.Equals(k?.GetValue(ValueName) as string, Command, StringComparison.OrdinalIgnoreCase);
    }

    public static void Apply(bool on)
    {
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunKey);
            if (on)
            {
                if (!IsOn())
                {
                    k.SetValue(ValueName, Command);
                    Log.Info($"자동 실행 등록: {Command}");
                }
            }
            else if (k.GetValue(ValueName) != null)
            {
                k.DeleteValue(ValueName, false);
                Log.Info("자동 실행 해제");
            }
        }
        catch (Exception ex)
        {
            Log.Error("자동 실행 설정 실패", ex);
        }
    }
}
