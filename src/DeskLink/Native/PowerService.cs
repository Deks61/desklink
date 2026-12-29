using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DeskLink.Native;

public sealed record PowerTimerState(string? Action, DateTimeOffset? TargetUtc, int RemainingSeconds);

public sealed class PowerService
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool LockWorkStation();

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);

    private readonly object _sync = new();
    private string? _scheduledAction;
    private DateTimeOffset? _targetUtc;

    public void Lock() => LockWorkStation();

    public void Sleep() => SetSuspendState(hibernate: false, forceCritical: false, disableWakeEvent: false);

    public void Shutdown(int delaySeconds = 0)
    {
        int sec = Math.Max(0, delaySeconds);
        RunShutdownTool($"/s /t {sec}");
        SetTimerState("shutdown", sec);
    }

    public void Restart(int delaySeconds = 0)
    {
        int sec = Math.Max(0, delaySeconds);
        RunShutdownTool($"/r /t {sec}");
        SetTimerState("restart", sec);
    }

    public void CancelScheduled()
    {
        RunShutdownTool("/a");
        lock (_sync)
        {
            _scheduledAction = null;
            _targetUtc = null;
        }
    }

    public PowerTimerState GetTimerState()
    {
        lock (_sync)
        {
            if (_scheduledAction is null || _targetUtc is null)
                return new PowerTimerState(null, null, 0);

            int remaining = (int)Math.Ceiling((_targetUtc.Value - DateTimeOffset.UtcNow).TotalSeconds);
            if (remaining <= 0)
            {
                _scheduledAction = null;
                _targetUtc = null;
                return new PowerTimerState(null, null, 0);
            }

            return new PowerTimerState(_scheduledAction, _targetUtc, remaining);
        }
    }

    private void SetTimerState(string action, int delaySeconds)
    {
        lock (_sync)
        {
            if (delaySeconds > 0)
            {
                _scheduledAction = action;
                _targetUtc = DateTimeOffset.UtcNow.AddSeconds(delaySeconds);
            }
            else
            {
                _scheduledAction = null;
                _targetUtc = null;
            }
        }
    }

    private static void RunShutdownTool(string args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "shutdown.exe",
            Arguments = args,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var proc = Process.Start(psi);
        proc?.WaitForExit(3000);
    }
}
