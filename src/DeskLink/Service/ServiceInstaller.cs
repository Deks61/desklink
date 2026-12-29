using System.Diagnostics;
using System.Runtime.InteropServices;
using DeskLink.Core;
using DeskLink.Network;
using DeskLink.Security;
using Microsoft.Win32;

namespace DeskLink.Service;

public static class ServiceInstaller
{
    public const string ServiceName = WindowsServiceHost.ServiceName;
    public const string DisplayName = "DeskLink Remote Service";
    public const string Description = "Удалённый доступ DeskLink до входа в Windows и на экране блокировки.";

    public static string InstallDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "DeskLink");

    public static string InstallExePath => Path.Combine(InstallDirectory, "DeskLink.exe");

    private const uint SC_MANAGER_CONNECT = 0x0001;
    private const uint SC_MANAGER_CREATE_SERVICE = 0x0002;
    private const uint SC_MANAGER_ALL_ACCESS = 0xF003F;

    private const uint SERVICE_QUERY_STATUS = 0x0004;
    private const uint SERVICE_START = 0x0010;
    private const uint SERVICE_STOP = 0x0020;
    private const uint SERVICE_CHANGE_CONFIG = 0x0002;
    private const uint DELETE = 0x00010000;
    private const uint SERVICE_ALL_ACCESS = 0xF01FF;

    private const uint SERVICE_WIN32_OWN_PROCESS = 0x00000010;
    private const uint SERVICE_AUTO_START = 0x00000002;
    private const uint SERVICE_ERROR_NORMAL = 0x00000001;
    private const uint SERVICE_STOPPED = 0x00000001;
    private const uint SERVICE_RUNNING = 0x00000004;
    private const uint SERVICE_CONTROL_STOP = 0x00000001;

    private const uint SERVICE_CONFIG_DESCRIPTION = 1;
    private const uint SERVICE_CONFIG_FAILURE_ACTIONS = 2;
    private const uint SC_ACTION_RESTART = 1;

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
    private struct SERVICE_DESCRIPTION
    {
        public string lpDescription;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SC_ACTION
    {
        public uint Type;
        public uint Delay;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SERVICE_FAILURE_ACTIONS
    {
        public uint dwResetPeriod;
        public string? lpRebootMsg;
        public string? lpCommand;
        public int cActions;
        public IntPtr lpsaActions;
    }

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenSCManagerW(string? lpMachineName, string? lpDatabaseName, uint dwDesiredAccess);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenServiceW(IntPtr hSCManager, string lpServiceName, uint dwDesiredAccess);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateServiceW(
        IntPtr hSCManager,
        string lpServiceName,
        string lpDisplayName,
        uint dwDesiredAccess,
        uint dwServiceType,
        uint dwStartType,
        uint dwErrorControl,
        string lpBinaryPathName,
        string? lpLoadOrderGroup,
        IntPtr lpdwTagId,
        string? lpDependencies,
        string? lpServiceStartName,
        string? lpPassword);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool ChangeServiceConfigW(
        IntPtr hService,
        uint dwServiceType,
        uint dwStartType,
        uint dwErrorControl,
        string lpBinaryPathName,
        string? lpLoadOrderGroup,
        IntPtr lpdwTagId,
        string? lpDependencies,
        string? lpServiceStartName,
        string? lpPassword,
        string lpDisplayName);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool ChangeServiceConfig2W(IntPtr hService, uint dwInfoLevel, IntPtr lpInfo);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool QueryServiceStatus(IntPtr hService, out SERVICE_STATUS lpServiceStatus);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool StartServiceW(IntPtr hService, int dwNumServiceArgs, string[]? lpServiceArgVectors);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool ControlService(IntPtr hService, uint dwControl, out SERVICE_STATUS lpServiceStatus);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DeleteService(IntPtr hService);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool CloseServiceHandle(IntPtr hSCObject);

    public static bool IsInstalledBinaryOutdated()
    {
        try
        {
            string? currentExe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(currentExe) || !File.Exists(currentExe) || !File.Exists(InstallExePath))
                return false;

            if (string.Equals(Path.GetFullPath(currentExe), Path.GetFullPath(InstallExePath), StringComparison.OrdinalIgnoreCase))
                return false;

            var curInfo = new FileInfo(currentExe);
            var instInfo = new FileInfo(InstallExePath);
            if (curInfo.Length != instInfo.Length)
                return true;

            if (Math.Abs((curInfo.LastWriteTimeUtc - instInfo.LastWriteTimeUtc).TotalSeconds) < 1)
                return false;

            using var sha = System.Security.Cryptography.SHA256.Create();
            using var s1 = File.OpenRead(currentExe);
            using var s2 = File.OpenRead(InstallExePath);
            byte[] h1 = sha.ComputeHash(s1);
            byte[] h2 = sha.ComputeHash(s2);
            return !h1.AsSpan().SequenceEqual(h2);
        }
        catch
        {
            return false;
        }
    }

    public static bool IsServiceInstalled()
    {
        IntPtr scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero)
            return false;
        try
        {
            IntPtr svc = OpenServiceW(scm, ServiceName, SERVICE_QUERY_STATUS);
            if (svc == IntPtr.Zero)
                return false;
            CloseServiceHandle(svc);
            return true;
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }

    public static bool IsServiceRunning()
    {
        IntPtr scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero)
            return false;
        try
        {
            IntPtr svc = OpenServiceW(scm, ServiceName, SERVICE_QUERY_STATUS);
            if (svc == IntPtr.Zero)
                return false;
            try
            {
                return QueryServiceStatus(svc, out var status) && status.dwCurrentState == SERVICE_RUNNING;
            }
            finally
            {
                CloseServiceHandle(svc);
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }

    public static bool InstallAndStart(string? sourceConfigPath, string? userDownloadsPath, out string message)
    {
        try
        {
            // 1. Stop existing service if running so binary can be replaced cleanly.
            IntPtr scmPre = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
            if (scmPre != IntPtr.Zero)
            {
                try
                {
                    IntPtr svcPre = OpenServiceW(scmPre, ServiceName, SERVICE_STOP | SERVICE_QUERY_STATUS);
                    if (svcPre != IntPtr.Zero)
                    {
                        try { StopServiceAndWait(svcPre, TimeSpan.FromSeconds(10)); }
                        finally { CloseServiceHandle(svcPre); }
                    }
                }
                finally
                {
                    CloseServiceHandle(scmPre);
                }
            }

            // 2. Copy binary into Program Files\DeskLink\DeskLink.exe.
            string? currentExe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(currentExe) || !File.Exists(currentExe))
            {
                message = "Не удалось определить путь к текущему DeskLink.exe.";
                return false;
            }

            Directory.CreateDirectory(InstallDirectory);
            if (!string.Equals(Path.GetFullPath(currentExe), Path.GetFullPath(InstallExePath), StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(currentExe, InstallExePath, overwrite: true);
            }

            // 3. Migrate config, trusted sessions, and optional cloudflared binary to ProgramData.
            string programDataCfgPath = AppConfig.GetProgramDataConfigPath();
            string programDataDir = Path.GetDirectoryName(programDataCfgPath)!;
            Directory.CreateDirectory(programDataDir);

            if (!string.IsNullOrWhiteSpace(sourceConfigPath) && File.Exists(sourceConfigPath))
            {
                var sourceStore = new ConfigStore(sourceConfigPath);
                var srcCfg = sourceStore.GetSnapshot();
                if (!string.IsNullOrWhiteSpace(userDownloadsPath)
                    && (string.IsNullOrWhiteSpace(srcCfg.SharedDirectory)
                        || srcCfg.SharedDirectory.Contains("systemprofile", StringComparison.OrdinalIgnoreCase)))
                {
                    srcCfg.SharedDirectory = userDownloadsPath;
                }

                var targetStore = new ConfigStore(programDataCfgPath);
                targetStore.Update(c =>
                {
                    c.Port = srcCfg.Port;
                    c.PinCode = srcCfg.PinCode;
                    c.SharedDirectory = srcCfg.SharedDirectory;
                    c.TunnelProvider = srcCfg.TunnelProvider;
                    c.CustomExternalUrl = srcCfg.CustomExternalUrl;
                    c.AutoStartTunnel = srcCfg.AutoStartTunnel;
                    c.DefaultScreenFps = srcCfg.DefaultScreenFps;
                    c.DefaultScreenQuality = srcCfg.DefaultScreenQuality;
                    c.DefaultScreenScale = srcCfg.DefaultScreenScale;
                    c.Paused = srcCfg.Paused;
                    c.MachineId = srcCfg.MachineId;
                    c.TelegramBotToken = srcCfg.TelegramBotToken;
                    c.TelegramChatId = srcCfg.TelegramChatId;
                    c.TelegramNotifyOnStart = srcCfg.TelegramNotifyOnStart;
                    c.TelegramIncludeQuickLogin = srcCfg.TelegramIncludeQuickLogin;
                });

                SessionStore.MergeSessionFiles(sourceConfigPath, programDataCfgPath, DateTimeOffset.UtcNow);

                // Copy cloudflared.exe if present in user directory.
                string srcBin = Path.Combine(Path.GetDirectoryName(sourceConfigPath)!, "bin", "cloudflared.exe");
                if (File.Exists(srcBin))
                {
                    string dstBin = TunnelManager.GetProgramDataCloudflaredPath();
                    Directory.CreateDirectory(Path.GetDirectoryName(dstBin)!);
                    File.Copy(srcBin, dstBin, overwrite: true);
                }
            }

            var effectiveCfg = new ConfigStore(programDataCfgPath).GetSnapshot();

            // 4. Allow SoftwareSASGeneration for Ctrl+Alt+Del (SendSAS) on Winlogon desktop.
            EnableSoftwareSasPolicy();

            // 5. Open firewall rules (we are already elevated).
            OpenFirewallRules(effectiveCfg.Port);

            // 6. Create or update Windows service.
            string binPath = $"\"{InstallExePath}\" --service";
            IntPtr scm = OpenSCManagerW(null, null, SC_MANAGER_ALL_ACCESS);
            if (scm == IntPtr.Zero)
            {
                message = $"Нет доступа к диспетчеру служб Windows (код {Marshal.GetLastWin32Error()}).";
                return false;
            }

            try
            {
                IntPtr svc = OpenServiceW(scm, ServiceName, SERVICE_ALL_ACCESS);
                if (svc == IntPtr.Zero)
                {
                    svc = CreateServiceW(
                        scm,
                        ServiceName,
                        DisplayName,
                        SERVICE_ALL_ACCESS,
                        SERVICE_WIN32_OWN_PROCESS,
                        SERVICE_AUTO_START,
                        SERVICE_ERROR_NORMAL,
                        binPath,
                        null,
                        IntPtr.Zero,
                        null,
                        null, // LocalSystem
                        null);

                    if (svc == IntPtr.Zero)
                    {
                        message = $"Не удалось создать службу (код {Marshal.GetLastWin32Error()}).";
                        return false;
                    }
                }
                else
                {
                    ChangeServiceConfigW(
                        svc,
                        SERVICE_WIN32_OWN_PROCESS,
                        SERVICE_AUTO_START,
                        SERVICE_ERROR_NORMAL,
                        binPath,
                        null,
                        IntPtr.Zero,
                        null,
                        null,
                        null,
                        DisplayName);
                }

                try
                {
                    SetServiceDescription(svc, Description);
                    SetServiceAutoRestart(svc);

                    // 7. Start service and wait until RUNNING.
                    if (!StartServiceW(svc, 0, null))
                    {
                        int startErr = Marshal.GetLastWin32Error();
                        if (startErr != 1056) // ERROR_SERVICE_ALREADY_RUNNING
                        {
                            message = $"Служба создана, но не запустилась (код {startErr}).";
                            return false;
                        }
                    }

                    if (!WaitForState(svc, SERVICE_RUNNING, TimeSpan.FromSeconds(15)))
                    {
                        message = "Служба запускается слишком долго. Проверьте C:\\ProgramData\\DeskLink\\service.log";
                        return false;
                    }
                }
                finally
                {
                    CloseServiceHandle(svc);
                }
            }
            finally
            {
                CloseServiceHandle(scm);
            }

            message = "Служба DeskLinkService установлена и запущена! Теперь ПК доступен даже на экране блокировки.";
            return true;
        }
        catch (Exception ex)
        {
            message = $"Ошибка установки службы: {ex.Message}";
            return false;
        }
    }

    public static bool StopAndUninstall(string? targetConfigPath, out string message)
    {
        try
        {
            IntPtr scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT | SC_MANAGER_CREATE_SERVICE);
            if (scm == IntPtr.Zero)
            {
                message = $"Нет доступа к диспетчеру служб (код {Marshal.GetLastWin32Error()}).";
                return false;
            }

            try
            {
                IntPtr svc = OpenServiceW(scm, ServiceName, SERVICE_STOP | SERVICE_QUERY_STATUS | DELETE);
                if (svc != IntPtr.Zero)
                {
                    try
                    {
                        StopServiceAndWait(svc, TimeSpan.FromSeconds(10));
                        if (!DeleteService(svc))
                        {
                            message = $"Не удалось удалить службу (код {Marshal.GetLastWin32Error()}).";
                            return false;
                        }
                    }
                    finally
                    {
                        CloseServiceHandle(svc);
                    }
                }
            }
            finally
            {
                CloseServiceHandle(scm);
            }

            // Merge updated config and trusted sessions back to user directory.
            string programDataCfgPath = AppConfig.GetProgramDataConfigPath();
            if (!string.IsNullOrWhiteSpace(targetConfigPath) && File.Exists(programDataCfgPath))
            {
                var srcStore = new ConfigStore(programDataCfgPath);
                var src = srcStore.GetSnapshot();
                var dstStore = new ConfigStore(targetConfigPath);
                dstStore.Update(c =>
                {
                    c.Port = src.Port;
                    c.PinCode = src.PinCode;
                    c.SharedDirectory = src.SharedDirectory;
                    c.TunnelProvider = src.TunnelProvider;
                    c.CustomExternalUrl = src.CustomExternalUrl;
                    c.AutoStartTunnel = src.AutoStartTunnel;
                    c.DefaultScreenFps = src.DefaultScreenFps;
                    c.DefaultScreenQuality = src.DefaultScreenQuality;
                    c.DefaultScreenScale = src.DefaultScreenScale;
                    c.Paused = src.Paused;
                    c.MachineId = src.MachineId;
                    c.TelegramBotToken = src.TelegramBotToken;
                    c.TelegramChatId = src.TelegramChatId;
                    c.TelegramNotifyOnStart = src.TelegramNotifyOnStart;
                    c.TelegramIncludeQuickLogin = src.TelegramIncludeQuickLogin;
                });
                SessionStore.MergeSessionFiles(programDataCfgPath, targetConfigPath, DateTimeOffset.UtcNow);
            }

            message = "Служба DeskLinkService остановлена и удалена. Приложение вернулось в обычный режим.";
            return true;
        }
        catch (Exception ex)
        {
            message = $"Ошибка удаления службы: {ex.Message}";
            return false;
        }
    }

    public static (bool Ok, string Message) LaunchElevatedInstaller(bool install, string configPath, string sharedDir)
    {
        string? exe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
            return (false, "Не удалось определить путь к DeskLink.exe.");

        string safeConfigPath = (configPath ?? string.Empty).TrimEnd('\\');
        string safeSharedDir = (sharedDir ?? string.Empty).TrimEnd('\\');
        string resultFile = Path.Combine(Path.GetTempPath(), $"desklink-svc-{Guid.NewGuid():N}.txt");
        string args = install
            ? $"--install-service --source-config \"{safeConfigPath}\" --user-downloads \"{safeSharedDir}\" --result-file \"{resultFile}\""
            : $"--uninstall-service --target-config \"{safeConfigPath}\" --result-file \"{resultFile}\"";

        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                Arguments = args,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            });

            if (proc is null)
                return (false, "Не удалось запустить установщик с правами администратора.");

            proc.WaitForExit();
            string msg = File.Exists(resultFile) ? File.ReadAllText(resultFile).Trim() : string.Empty;
            try { if (File.Exists(resultFile)) File.Delete(resultFile); } catch { }

            if (string.IsNullOrWhiteSpace(msg))
                msg = proc.ExitCode == 0 ? "Готово." : $"Установщик завершился с кодом {proc.ExitCode}.";

            return (proc.ExitCode == 0, msg);
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return (false, "Запрос прав администратора (UAC) отменён.");
        }
        catch (Exception ex)
        {
            return (false, $"Ошибка запуска установщика: {ex.Message}");
        }
    }

    private static void StopServiceAndWait(IntPtr svc, TimeSpan timeout)
    {
        if (QueryServiceStatus(svc, out var status) && status.dwCurrentState == SERVICE_STOPPED)
            return;

        ControlService(svc, SERVICE_CONTROL_STOP, out _);
        WaitForState(svc, SERVICE_STOPPED, timeout);
    }

    private static bool WaitForState(IntPtr svc, uint desiredState, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            if (QueryServiceStatus(svc, out var status) && status.dwCurrentState == desiredState)
                return true;
            Thread.Sleep(250);
        }
        return false;
    }

    private static void SetServiceDescription(IntPtr svc, string description)
    {
        var desc = new SERVICE_DESCRIPTION { lpDescription = description };
        IntPtr ptr = Marshal.AllocHGlobal(Marshal.SizeOf(desc));
        try
        {
            Marshal.StructureToPtr(desc, ptr, false);
            ChangeServiceConfig2W(svc, SERVICE_CONFIG_DESCRIPTION, ptr);
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    private static void SetServiceAutoRestart(IntPtr svc)
    {
        var actions = new SC_ACTION[]
        {
            new() { Type = SC_ACTION_RESTART, Delay = 3000 },
            new() { Type = SC_ACTION_RESTART, Delay = 5000 },
            new() { Type = SC_ACTION_RESTART, Delay = 10000 }
        };

        int actionSize = Marshal.SizeOf<SC_ACTION>();
        IntPtr actionsPtr = Marshal.AllocHGlobal(actionSize * actions.Length);
        IntPtr infoPtr = Marshal.AllocHGlobal(Marshal.SizeOf<SERVICE_FAILURE_ACTIONS>());
        try
        {
            for (int i = 0; i < actions.Length; i++)
                Marshal.StructureToPtr(actions[i], IntPtr.Add(actionsPtr, i * actionSize), false);

            var fa = new SERVICE_FAILURE_ACTIONS
            {
                dwResetPeriod = 86400,
                lpRebootMsg = null,
                lpCommand = null,
                cActions = actions.Length,
                lpsaActions = actionsPtr
            };
            Marshal.StructureToPtr(fa, infoPtr, false);
            ChangeServiceConfig2W(svc, SERVICE_CONFIG_FAILURE_ACTIONS, infoPtr);
        }
        finally
        {
            Marshal.FreeHGlobal(infoPtr);
            Marshal.FreeHGlobal(actionsPtr);
        }
    }

    private static void EnableSoftwareSasPolicy()
    {
        try
        {
            using var key = Registry.LocalMachine.CreateSubKey(
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System",
                writable: true);
            if (key is null)
                return;

            object? current = key.GetValue("SoftwareSASGeneration");
            int val = current is int i ? i : 0;
            if (val < 1)
                key.SetValue("SoftwareSASGeneration", 3, RegistryValueKind.DWord);
        }
        catch
        {
            // Non-fatal if policy is locked by enterprise GPO.
        }
    }

    private static void OpenFirewallRules(int port)
    {
        int discPort = UdpDiscoveryResponder.DefaultDiscoveryPort;
        string cmds = $"/c netsh advfirewall firewall delete rule name=\"DeskLink\" >nul 2>&1 " +
                      $"& netsh advfirewall firewall add rule name=\"DeskLink\" dir=in action=allow protocol=TCP localport={port} >nul 2>&1 " +
                      $"& netsh advfirewall firewall delete rule name=\"DeskLink Discovery\" >nul 2>&1 " +
                      $"& netsh advfirewall firewall add rule name=\"DeskLink Discovery\" dir=in action=allow protocol=UDP localport={discPort} >nul 2>&1";
        try
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = cmds,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            p?.WaitForExit(5000);
        }
        catch
        {
            // Non-fatal firewall setup error.
        }
    }
}
