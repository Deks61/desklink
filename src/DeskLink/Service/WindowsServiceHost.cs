using System.Runtime.InteropServices;

namespace DeskLink.Service;

internal static class WindowsServiceHost
{
    public const string ServiceName = "DeskLinkService";

    private const uint SERVICE_WIN32_OWN_PROCESS = 0x00000010;
    private const uint SERVICE_STOPPED = 0x00000001;
    private const uint SERVICE_START_PENDING = 0x00000002;
    private const uint SERVICE_STOP_PENDING = 0x00000003;
    private const uint SERVICE_RUNNING = 0x00000004;

    private const uint SERVICE_ACCEPT_STOP = 0x00000001;
    private const uint SERVICE_ACCEPT_SHUTDOWN = 0x00000004;
    private const uint SERVICE_ACCEPT_POWEREVENT = 0x00000040;
    private const uint SERVICE_ACCEPT_SESSIONCHANGE = 0x00000080;

    private const uint SERVICE_CONTROL_STOP = 0x00000001;
    private const uint SERVICE_CONTROL_SHUTDOWN = 0x00000005;
    private const uint SERVICE_CONTROL_POWEREVENT = 0x0000000D;
    private const uint SERVICE_CONTROL_SESSIONCHANGE = 0x0000000E;

    private const int PBT_APMRESUMEAUTOMATIC = 0x0012;

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_STATUS
    {
        public uint dwServiceType;
        public uint dwCurrentState;
        public uint dwControlsAccepted;
        public uint dwWin32ExitCode;
        public uint dwServiceSpecificExitCode;
        public uint dwCheckPoint;
        public uint dwWaitHint;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SERVICE_TABLE_ENTRY
    {
        public string? lpServiceName;
        public ServiceMainDelegate? lpServiceProc;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void ServiceMainDelegate(int argc, IntPtr argv);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate uint HandlerExDelegate(uint dwControl, uint dwEventType, IntPtr lpEventData, IntPtr lpContext);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool StartServiceCtrlDispatcherW(SERVICE_TABLE_ENTRY[] lpServiceStartTable);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr RegisterServiceCtrlHandlerExW(
        string lpServiceName,
        HandlerExDelegate lpHandlerProc,
        IntPtr lpContext);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool SetServiceStatus(IntPtr hServiceStatus, ref SERVICE_STATUS lpServiceStatus);

    // Keep delegates pinned in static fields so GC never collects native callbacks.
    private static ServiceMainDelegate? _serviceMainCallback;
    private static HandlerExDelegate? _controlHandlerCallback;
    private static IntPtr _statusHandle;
    private static ServiceRunner? _runner;
    private static ManualResetEventSlim? _stopEvent;

    public static int Run()
    {
        _serviceMainCallback = ServiceMain;
        _controlHandlerCallback = ControlHandler;

        var table = new SERVICE_TABLE_ENTRY[]
        {
            new() { lpServiceName = ServiceName, lpServiceProc = _serviceMainCallback },
            new() { lpServiceName = null, lpServiceProc = null }
        };

        if (!StartServiceCtrlDispatcherW(table))
        {
            int err = Marshal.GetLastWin32Error();
            ServiceLog.Error($"StartServiceCtrlDispatcherW failed with error {err}");
            return err;
        }

        return 0;
    }

    private static void ServiceMain(int argc, IntPtr argv)
    {
        _stopEvent = new ManualResetEventSlim(false);
        _statusHandle = RegisterServiceCtrlHandlerExW(ServiceName, _controlHandlerCallback!, IntPtr.Zero);
        if (_statusHandle == IntPtr.Zero)
        {
            ServiceLog.Error($"RegisterServiceCtrlHandlerExW failed: {Marshal.GetLastWin32Error()}");
            return;
        }

        ReportStatus(SERVICE_START_PENDING, 0, waitHintMs: 15000);

        try
        {
            _runner = new ServiceRunner();
            _runner.StartAsync().GetAwaiter().GetResult();
            ReportStatus(
                SERVICE_RUNNING,
                SERVICE_ACCEPT_STOP | SERVICE_ACCEPT_SHUTDOWN | SERVICE_ACCEPT_SESSIONCHANGE | SERVICE_ACCEPT_POWEREVENT,
                waitHintMs: 0);
            ServiceLog.Info("DeskLinkService entered RUNNING state.");
            _stopEvent.Wait();
        }
        catch (Exception ex)
        {
            ServiceLog.Error("DeskLinkService failed to start", ex);
            ReportStatus(SERVICE_STOPPED, 0, 0, exitCode: 1);
            return;
        }

        ReportStatus(SERVICE_STOP_PENDING, 0, waitHintMs: 10000);
        try
        {
            _runner?.StopAsync().GetAwaiter().GetResult();
            _runner?.Dispose();
            _runner = null;
        }
        catch (Exception ex)
        {
            ServiceLog.Error("DeskLinkService stop error", ex);
        }

        _stopEvent?.Dispose();
        _stopEvent = null;
        ReportStatus(SERVICE_STOPPED, 0, waitHintMs: 0);
        ServiceLog.Info("DeskLinkService stopped cleanly.");
    }

    private static uint ControlHandler(uint dwControl, uint dwEventType, IntPtr lpEventData, IntPtr lpContext)
    {
        switch (dwControl)
        {
            case SERVICE_CONTROL_STOP:
            case SERVICE_CONTROL_SHUTDOWN:
                ReportStatus(SERVICE_STOP_PENDING, 0, waitHintMs: 10000);
                _stopEvent?.Set();
                return 0;

            case SERVICE_CONTROL_SESSIONCHANGE:
                _runner?.NotifySessionChanged(dwEventType);
                return 0;

            case SERVICE_CONTROL_POWEREVENT:
                if (dwEventType == PBT_APMRESUMEAUTOMATIC)
                    _runner?.NotifyPowerResume();
                return 0;

            default:
                return 0;
        }
    }

    private static void ReportStatus(uint state, uint controlsAccepted, uint waitHintMs, uint exitCode = 0)
    {
        var status = new SERVICE_STATUS
        {
            dwServiceType = SERVICE_WIN32_OWN_PROCESS,
            dwCurrentState = state,
            dwControlsAccepted = controlsAccepted,
            dwWin32ExitCode = exitCode,
            dwServiceSpecificExitCode = 0,
            dwCheckPoint = state is SERVICE_RUNNING or SERVICE_STOPPED ? 0u : 1u,
            dwWaitHint = waitHintMs
        };
        SetServiceStatus(_statusHandle, ref status);
    }
}
