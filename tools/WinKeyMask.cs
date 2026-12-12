// WinKeyMask: pressing and releasing the Windows key on its own no longer opens the Start menu.
//
// Windows opens Start when the Win key goes up with no other key pressed in between. A low-level
// keyboard hook holds back that lone Win-up and replays it right after an unassigned "mask" key
// (VK 0xE8), so the shell sees a key combination and does nothing (the same trick AutoHotkey uses).
// All Win+... shortcuts (whkd, Windows' own) work as before; Start still opens with Ctrl+Esc or a
// click on the Start button. Part of OmarchyHelper (disable with --keep-start-menu-key).
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

static class WinKeyMask
{
    delegate IntPtr LowLevelKeyboardProc(int code, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr extraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Explicit, Size = 40)]           // sizeof(INPUT) on x64
    struct INPUT { [FieldOffset(0)] public uint type; [FieldOffset(8)] public KEYBDINPUT ki; }

    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, LowLevelKeyboardProc proc, IntPtr mod, uint thread);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint count, INPUT[] inputs, int size);
    [DllImport("kernel32.dll")] static extern IntPtr GetModuleHandle(string name);

    const int WH_KEYBOARD_LL = 13;
    const int WM_KEYDOWN = 0x100, WM_SYSKEYDOWN = 0x104;
    const uint VK_LWIN = 0x5B, VK_RWIN = 0x5C, VK_MASK = 0xE8;  // 0xE8: unassigned virtual key
    const uint KEYEVENTF_KEYUP = 2, LLKHF_INJECTED = 0x10;
    static readonly IntPtr Mark = new IntPtr(0x4F4D4B);          // tags our own injected keys

    static readonly LowLevelKeyboardProc proc = Hook;            // keep the delegate alive
    static IntPtr hook;
    static bool winDown, comboUsed;

    public static bool Start()
    {
        using (var p = Process.GetCurrentProcess())
            hook = SetWindowsHookEx(WH_KEYBOARD_LL, proc, GetModuleHandle(p.MainModule.ModuleName), 0);
        return hook != IntPtr.Zero;
    }

    // Presses and releases the mask key: harmless, but this process then got the last input, which Windows
    // requires for handing the foreground to another window (see LauncherFocus.cs).
    public static void TapMaskKey()
    {
        var inputs = new INPUT[2];
        inputs[0] = Key(VK_MASK, 0);
        inputs[1] = Key(VK_MASK, KEYEVENTF_KEYUP);
        SendInput(2, inputs, Marshal.SizeOf(typeof(INPUT)));
    }

    static IntPtr Hook(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            var k = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
            if ((k.flags & LLKHF_INJECTED) != 0 && k.extraInfo == Mark) return CallNextHookEx(hook, code, wParam, lParam);
            bool down = (int)wParam == WM_KEYDOWN || (int)wParam == WM_SYSKEYDOWN;

            if (k.vkCode == VK_LWIN || k.vkCode == VK_RWIN)
            {
                if (down)
                {
                    if (!winDown) { winDown = true; comboUsed = false; }
                }
                else
                {
                    bool lone = winDown && !comboUsed;
                    winDown = false;
                    if (lone)
                    {
                        // swallow this Win-up and replay it after the mask key
                        var inputs = new INPUT[3];
                        inputs[0] = Key(VK_MASK, 0);
                        inputs[1] = Key(VK_MASK, KEYEVENTF_KEYUP);
                        inputs[2] = Key((ushort)k.vkCode, KEYEVENTF_KEYUP);
                        SendInput(3, inputs, Marshal.SizeOf(typeof(INPUT)));
                        return (IntPtr)1;
                    }
                }
            }
            else if (down && winDown) comboUsed = true;
        }
        return CallNextHookEx(hook, code, wParam, lParam);
    }

    static INPUT Key(uint vk, uint flags)
    {
        var i = new INPUT { type = 1 };
        i.ki.wVk = (ushort)vk;
        i.ki.dwFlags = flags | (vk == VK_LWIN || vk == VK_RWIN ? 1u : 0u);   // Win keys are extended keys
        i.ki.dwExtraInfo = Mark;
        return i;
    }
}
