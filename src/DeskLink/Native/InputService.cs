using System.Runtime.InteropServices;

namespace DeskLink.Native;

public sealed record UnlockResult(bool Ok, string State, string Message);

public sealed class InputService
{
    private const uint INPUT_MOUSE = 0;
    private const uint INPUT_KEYBOARD = 1;

    private const uint MOUSEEVENTF_MOVE = 0x0001;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    private const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
    private const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
    private const uint MOUSEEVENTF_WHEEL = 0x0800;
    private const uint MOUSEEVENTF_HWHEEL = 0x1000;
    private const uint MOUSEEVENTF_VIRTUALDESK = 0x4000;
    private const uint MOUSEEVENTF_ABSOLUTE = 0x8000;

    private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint KEYEVENTF_UNICODE = 0x0004;

    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;

    [StructLayout(LayoutKind.Sequential)]
    public struct INPUT
    {
        public uint Type;
        public InputUnion Union;
    }

    [StructLayout(LayoutKind.Explicit)]
    public struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT Mouse;
        [FieldOffset(0)] public KEYBDINPUT Keyboard;
        [FieldOffset(0)] public HARDWAREINPUT Hardware;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MOUSEINPUT
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint DwFlags;
        public uint Time;
        public IntPtr DwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct KEYBDINPUT
    {
        public ushort WVk;
        public ushort WScan;
        public uint DwFlags;
        public uint Time;
        public IntPtr DwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct HARDWAREINPUT
    {
        public uint UMsg;
        public ushort WParamL;
        public ushort WParamH;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKeyW(uint uCode, uint uMapType);

    private static readonly Dictionary<string, (ushort Vk, bool Extended)> KeyMap = BuildKeyMap();

    public void MoveRelative(int dx, int dy)
    {
        if (dx == 0 && dy == 0)
            return;

        SendMouse(dx, dy, 0, MOUSEEVENTF_MOVE);
    }

    public void MoveAbsolute(double normX, double normY, int monitorIndex)
    {
        var monitors = Win32Desktop.EnumMonitors();
        if (monitors.Count == 0)
            return;

        int idx = Math.Clamp(monitorIndex, 0, monitors.Count - 1);
        var bounds = monitors[idx];

        double cx = Math.Clamp(normX, 0.0, 1.0);
        double cy = Math.Clamp(normY, 0.0, 1.0);

        int px = bounds.Left + (int)Math.Round(cx * Math.Max(1, bounds.Width - 1));
        int py = bounds.Top + (int)Math.Round(cy * Math.Max(1, bounds.Height - 1));

        int vx = GetSystemMetrics(SM_XVIRTUALSCREEN);
        int vy = GetSystemMetrics(SM_YVIRTUALSCREEN);
        int vw = Math.Max(1, GetSystemMetrics(SM_CXVIRTUALSCREEN));
        int vh = Math.Max(1, GetSystemMetrics(SM_CYVIRTUALSCREEN));

        int absX = (int)Math.Round((px - vx) * 65535.0 / Math.Max(1, vw - 1));
        int absY = (int)Math.Round((py - vy) * 65535.0 / Math.Max(1, vh - 1));

        SendMouse(
            Math.Clamp(absX, 0, 65535),
            Math.Clamp(absY, 0, 65535),
            0,
            MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK);
    }

    public void MouseAction(string button, string action)
    {
        (uint downFlag, uint upFlag) = button.ToLowerInvariant() switch
        {
            "right" => (MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP),
            "middle" => (MOUSEEVENTF_MIDDLEDOWN, MOUSEEVENTF_MIDDLEUP),
            _ => (MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP)
        };

        switch (action.ToLowerInvariant())
        {
            case "down":
                SendMouse(0, 0, 0, downFlag);
                break;
            case "up":
                SendMouse(0, 0, 0, upFlag);
                break;
            case "dblclick":
                SendInputs([
                    CreateMouseInput(0, 0, 0, downFlag),
                    CreateMouseInput(0, 0, 0, upFlag),
                    CreateMouseInput(0, 0, 0, downFlag),
                    CreateMouseInput(0, 0, 0, upFlag)
                ]);
                break;
            default:
                SendInputs([
                    CreateMouseInput(0, 0, 0, downFlag),
                    CreateMouseInput(0, 0, 0, upFlag)
                ]);
                break;
        }
    }

    public void Scroll(int deltaX, int deltaY)
    {
        var list = new List<INPUT>(2);
        if (deltaY != 0)
            list.Add(CreateMouseInput(0, 0, unchecked((uint)deltaY), MOUSEEVENTF_WHEEL));
        if (deltaX != 0)
            list.Add(CreateMouseInput(0, 0, unchecked((uint)deltaX), MOUSEEVENTF_HWHEEL));

        if (list.Count > 0)
            SendInputs(list.ToArray());
    }

    public void TypeText(string text)
    {
        if (string.IsNullOrEmpty(text))
            return;

        var batch = new List<INPUT>(128);
        foreach (char ch in text)
        {
            if (ch == '\r')
                continue;

            if (ch == '\n')
            {
                batch.Add(CreateVirtualKeyInput(0x0D, false, false));
                batch.Add(CreateVirtualKeyInput(0x0D, true, false));
            }
            else if (ch == '\t')
            {
                batch.Add(CreateVirtualKeyInput(0x09, false, false));
                batch.Add(CreateVirtualKeyInput(0x09, true, false));
            }
            else
            {
                batch.Add(CreateUnicodeInput(ch, false));
                batch.Add(CreateUnicodeInput(ch, true));
            }

            if (batch.Count >= 128)
            {
                SendInputs(batch.ToArray());
                batch.Clear();
            }
        }

        if (batch.Count > 0)
            SendInputs(batch.ToArray());
    }

    public bool TypePasswordSlow(string password, int delayMs = 35)
    {
        if (string.IsNullOrEmpty(password))
            return true;

        bool allOk = true;
        int safeDelay = Math.Clamp(delayMs, 5, 150);
        foreach (char ch in password)
        {
            if (ch is '\r' or '\n')
                continue;

            bool sent;
            if (ch is >= '0' and <= '9')
            {
                ushort vk = ch;
                ushort scan = (ushort)MapVirtualKeyW(vk, 0);
                bool downOk = SendInputs([
                    new INPUT
                    {
                        Type = INPUT_KEYBOARD,
                        Union = new InputUnion
                        {
                            Keyboard = new KEYBDINPUT { WVk = vk, WScan = scan, DwFlags = 0 }
                        }
                    }
                ]);
                Thread.Sleep(12);
                bool upOk = SendInputs([
                    new INPUT
                    {
                        Type = INPUT_KEYBOARD,
                        Union = new InputUnion
                        {
                            Keyboard = new KEYBDINPUT { WVk = vk, WScan = scan, DwFlags = KEYEVENTF_KEYUP }
                        }
                    }
                ]);
                sent = downOk && upOk;
            }
            else
            {
                bool downOk = SendInputs([CreateUnicodeInput(ch, false)]);
                Thread.Sleep(12);
                bool upOk = SendInputs([CreateUnicodeInput(ch, true)]);
                sent = downOk && upOk;
            }

            if (!sent)
                allOk = false;

            Thread.Sleep(safeDelay);
        }

        return allOk;
    }

    public UnlockResult ExecuteUnlockSequence(
        string? password,
        bool pressEnter,
        bool useSas,
        Func<string> getDesktopState,
        Action? ensureDesktop = null,
        Action? wakeDisplay = null,
        Func<bool>? sendSas = null,
        Action<IReadOnlyList<string>>? sendKeyCombo = null,
        Func<string, int, bool>? typePassword = null,
        Action<int, int>? moveRelative = null,
        Action<int>? sleep = null,
        Action<string>? log = null)
    {
        var wake = wakeDisplay ?? Win32Desktop.WakeDisplay;
        var sas = sendSas ?? Win32Desktop.TrySendSas;
        var keys = sendKeyCombo ?? SendKeyCombo;
        var type = typePassword ?? TypePasswordSlow;
        var move = moveRelative ?? MoveRelative;
        var wait = sleep ?? Thread.Sleep;

        string initialState = getDesktopState();
        if (log is not null)
            log($"Unlock requested: desktopBefore={initialState}, inputDesktop={Win32Desktop.GetInputDesktopName()}, hasPwd={!string.IsNullOrEmpty(password)}, pwdLen={password?.Length ?? 0}, pressEnter={pressEnter}, useSas={useSas}");

        if (string.Equals(initialState, "default", StringComparison.OrdinalIgnoreCase))
        {
            wake();
            move(1, 0);
            move(-1, 0);
            return new UnlockResult(true, "already_unlocked", "ПК уже разблокирован (экран разбужен)");
        }

        ensureDesktop?.Invoke();
        wake();
        move(1, 0);
        move(-1, 0);
        wait(250);
        ensureDesktop?.Invoke();

        if (useSas)
        {
            bool sasOk = sas();
            log?.Invoke($"Unlock SAS sent={sasOk}");
        }
        else
        {
            keys(["space"]);
        }

        wait(1000);
        ensureDesktop?.Invoke();
        if (log is not null)
            log($"Unlock after wake: state={getDesktopState()}, inputDesktop={Win32Desktop.GetInputDesktopName()}");

        if (string.IsNullOrEmpty(password))
            return new UnlockResult(true, "woken", "Экран блокировки разбужен");

        keys(["ctrl", "a"]);
        wait(50);
        keys(["backspace"]);
        wait(80);

        bool typedOk = type(password, 35);
        if (!typedOk)
        {
            log?.Invoke("Unlock aborted/failed: SendInput blocked by OS.");
            return new UnlockResult(
                false,
                "input_blocked",
                "Windows заблокировала ввод на экране блокировки. Убедитесь, что установлена Служба Windows в Настройках на ПК.");
        }

        if (pressEnter)
        {
            wait(180);
            keys(["enter"]);
        }

        for (int i = 0; i < 10; i++)
        {
            wait(250);
            ensureDesktop?.Invoke();
            if (string.Equals(getDesktopState(), "default", StringComparison.OrdinalIgnoreCase))
            {
                log?.Invoke("Unlock finished: desktopAfter=default (unlocked)");
                return new UnlockResult(true, "unlocked", "ПК разблокирован!");
            }
        }

        string afterState = getDesktopState();
        log?.Invoke($"Unlock finished: desktopAfter={afterState} (submitted)");
        return new UnlockResult(
            true,
            "submitted",
            "Пароль отправлен (если экран не открылся — проверьте пароль/PIN или раскладку)");
    }

    public static bool IsKnownKey(string? key) => TryResolveKey(key, out _, out _);

    public static bool TryResolveKey(string? key, out ushort vk, out bool extended)
    {
        vk = 0;
        extended = false;
        if (string.IsNullOrWhiteSpace(key))
            return false;

        if (!KeyMap.TryGetValue(key.Trim().ToLowerInvariant(), out var mapped))
            return false;

        vk = mapped.Vk;
        extended = mapped.Extended;
        return true;
    }

    public void KeyAction(string key, bool down)
    {
        if (!TryResolveKey(key, out ushort vk, out bool extended))
            return;

        SendInputs([CreateVirtualKeyInput(vk, keyUp: !down, extended)]);
    }

    public void SendKeyCombo(IReadOnlyList<string> keys)
    {
        if (keys is null || keys.Count == 0)
            return;

        var resolved = new List<(ushort Vk, bool Extended)>(keys.Count);
        foreach (string raw in keys)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;

            string key = raw.Trim().ToLowerInvariant();
            if (KeyMap.TryGetValue(key, out var mapped))
                resolved.Add(mapped);
        }

        if (resolved.Count == 0)
            return;

        var inputs = new List<INPUT>(resolved.Count * 2);
        for (int i = 0; i < resolved.Count; i++)
            inputs.Add(CreateVirtualKeyInput(resolved[i].Vk, false, resolved[i].Extended));
        for (int i = resolved.Count - 1; i >= 0; i--)
            inputs.Add(CreateVirtualKeyInput(resolved[i].Vk, true, resolved[i].Extended));

        SendInputs(inputs.ToArray());
    }

    private static void SendMouse(int dx, int dy, uint mouseData, uint flags) =>
        SendInputs([CreateMouseInput(dx, dy, mouseData, flags)]);

    private static bool SendInputs(INPUT[] inputs)
    {
        if (inputs.Length == 0)
            return true;
        return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>()) == inputs.Length;
    }

    private static INPUT CreateMouseInput(int dx, int dy, uint mouseData, uint flags) =>
        new()
        {
            Type = INPUT_MOUSE,
            Union = new InputUnion
            {
                Mouse = new MOUSEINPUT
                {
                    Dx = dx,
                    Dy = dy,
                    MouseData = mouseData,
                    DwFlags = flags
                }
            }
        };

    private static INPUT CreateVirtualKeyInput(ushort vk, bool keyUp, bool extended)
    {
        uint flags = 0;
        if (keyUp)
            flags |= KEYEVENTF_KEYUP;
        if (extended)
            flags |= KEYEVENTF_EXTENDEDKEY;

        ushort scan = (ushort)MapVirtualKeyW(vk, 0);
        return new INPUT
        {
            Type = INPUT_KEYBOARD,
            Union = new InputUnion
            {
                Keyboard = new KEYBDINPUT
                {
                    WVk = vk,
                    WScan = scan,
                    DwFlags = flags
                }
            }
        };
    }

    private static INPUT CreateUnicodeInput(char ch, bool keyUp)
    {
        uint flags = KEYEVENTF_UNICODE | (keyUp ? KEYEVENTF_KEYUP : 0);
        return new INPUT
        {
            Type = INPUT_KEYBOARD,
            Union = new InputUnion
            {
                Keyboard = new KEYBDINPUT
                {
                    WVk = 0,
                    WScan = ch,
                    DwFlags = flags
                }
            }
        };
    }

    private static Dictionary<string, (ushort Vk, bool Extended)> BuildKeyMap()
    {
        var map = new Dictionary<string, (ushort, bool)>(StringComparer.OrdinalIgnoreCase)
        {
            ["ctrl"] = (0x11, false),
            ["control"] = (0x11, false),
            ["lctrl"] = (0xA2, false),
            ["rctrl"] = (0xA3, true),
            ["alt"] = (0x12, false),
            ["lalt"] = (0xA4, false),
            ["ralt"] = (0xA5, true),
            ["shift"] = (0x10, false),
            ["lshift"] = (0xA0, false),
            ["rshift"] = (0xA1, false),
            ["win"] = (0x5B, true),
            ["meta"] = (0x5B, true),
            ["enter"] = (0x0D, false),
            ["return"] = (0x0D, false),
            ["backspace"] = (0x08, false),
            ["tab"] = (0x09, false),
            ["esc"] = (0x1B, false),
            ["escape"] = (0x1B, false),
            ["delete"] = (0x2E, true),
            ["del"] = (0x2E, true),
            ["insert"] = (0x2D, true),
            ["space"] = (0x20, false),
            ["left"] = (0x25, true),
            ["up"] = (0x26, true),
            ["right"] = (0x27, true),
            ["down"] = (0x28, true),
            ["home"] = (0x24, true),
            ["end"] = (0x23, true),
            ["pgup"] = (0x21, true),
            ["pageup"] = (0x21, true),
            ["pgdn"] = (0x22, true),
            ["pagedown"] = (0x22, true),
            ["printscreen"] = (0x2C, true),
            ["media_play_pause"] = (0xB3, true),
            ["media_next"] = (0xB0, true),
            ["media_prev"] = (0xB1, true),
            ["media_stop"] = (0xB2, true),
            ["volume_mute"] = (0xAD, true),
            ["volume_down"] = (0xAE, true),
            ["volume_up"] = (0xAF, true)
        };

        for (char c = 'a'; c <= 'z'; c++)
            map[c.ToString()] = ((ushort)(0x41 + (c - 'a')), false);

        for (char c = '0'; c <= '9'; c++)
            map[c.ToString()] = ((ushort)(0x30 + (c - '0')), false);

        for (int f = 1; f <= 12; f++)
            map[$"f{f}"] = ((ushort)(0x6F + f), false);

        return map;
    }
}
