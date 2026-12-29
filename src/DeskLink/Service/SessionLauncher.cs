using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DeskLink.Service;

internal static class SessionLauncher
{
    private const uint INVALID_SESSION_ID = 0xFFFFFFFF;
    private const uint TOKEN_ALL_ACCESS = 0xF01FF;
    private const uint MAXIMUM_ALLOWED = 0x02000000;
    private const int SecurityImpersonation = 2;
    private const int TokenPrimary = 1;
    private const int TokenSessionId = 12;

    private const uint CREATE_NO_WINDOW = 0x08000000;
    private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;
    private const uint NORMAL_PRIORITY_CLASS = 0x00000020;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX;
        public int dwY;
        public int dwXSize;
        public int dwYSize;
        public int dwXCountChars;
        public int dwYCountChars;
        public int dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    [DllImport("kernel32.dll")]
    public static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DuplicateTokenEx(
        IntPtr hExistingToken,
        uint dwDesiredAccess,
        IntPtr lpTokenAttributes,
        int impersonationLevel,
        int tokenType,
        out IntPtr phNewToken);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool SetTokenInformation(
        IntPtr tokenHandle,
        int tokenInformationClass,
        ref uint tokenInformation,
        int tokenInformationLength);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessAsUserW(
        IntPtr hToken,
        string? lpApplicationName,
        string lpCommandLine,
        IntPtr lpProcessAttributes,
        IntPtr lpThreadAttributes,
        bool bInheritHandles,
        uint dwCreationFlags,
        IntPtr lpEnvironment,
        string? lpCurrentDirectory,
        ref STARTUPINFO lpStartupInfo,
        out PROCESS_INFORMATION lpProcessInformation);

    public static Process? LaunchSystemProcessInActiveConsoleSession(
        string exePath,
        string arguments,
        out uint sessionId)
    {
        sessionId = WTSGetActiveConsoleSessionId();
        if (sessionId == INVALID_SESSION_ID)
            return null;

        IntPtr hToken = IntPtr.Zero;
        IntPtr hDupToken = IntPtr.Zero;

        try
        {
            if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ALL_ACCESS, out hToken))
            {
                ServiceLog.Warn($"OpenProcessToken failed: {Marshal.GetLastWin32Error()}");
                return null;
            }

            if (!DuplicateTokenEx(
                hToken,
                MAXIMUM_ALLOWED,
                IntPtr.Zero,
                SecurityImpersonation,
                TokenPrimary,
                out hDupToken))
            {
                ServiceLog.Warn($"DuplicateTokenEx failed: {Marshal.GetLastWin32Error()}");
                return null;
            }

            uint targetSession = sessionId;
            if (!SetTokenInformation(hDupToken, TokenSessionId, ref targetSession, sizeof(uint)))
            {
                ServiceLog.Warn($"SetTokenInformation(TokenSessionId={sessionId}) failed: {Marshal.GetLastWin32Error()}");
                return null;
            }

            var si = new STARTUPINFO
            {
                cb = Marshal.SizeOf<STARTUPINFO>(),
                lpDesktop = @"winsta0\default"
            };

            string commandLine = $"\"{exePath}\" {arguments}";
            string? workDir = Path.GetDirectoryName(exePath);
            uint flags = NORMAL_PRIORITY_CLASS | CREATE_NO_WINDOW | CREATE_UNICODE_ENVIRONMENT;

            if (!CreateProcessAsUserW(
                hDupToken,
                exePath,
                commandLine,
                IntPtr.Zero,
                IntPtr.Zero,
                bInheritHandles: false,
                flags,
                IntPtr.Zero,
                workDir,
                ref si,
                out var pi))
            {
                ServiceLog.Warn($"CreateProcessAsUserW failed (session {sessionId}): {Marshal.GetLastWin32Error()}");
                return null;
            }

            CloseHandle(pi.hThread);
            CloseHandle(pi.hProcess);

            return Process.GetProcessById(pi.dwProcessId);
        }
        catch (Exception ex)
        {
            ServiceLog.Error("LaunchSystemProcessInActiveConsoleSession failed", ex);
            return null;
        }
        finally
        {
            if (hDupToken != IntPtr.Zero)
                CloseHandle(hDupToken);
            if (hToken != IntPtr.Zero)
                CloseHandle(hToken);
        }
    }
}
