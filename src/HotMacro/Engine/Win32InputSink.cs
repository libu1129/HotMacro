using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using HotMacro.Model;
using HotMacro.Native;
using static HotMacro.Native.NativeMethods;

namespace HotMacro.Engine
{
    /// <summary>SendInput으로 실제 입력을 보낸다.</summary>
    public sealed class Win32InputSink : IInputSink
    {
        private const uint MOUSEEVENTF_ABSOLUTE = 0x8000;
        private const uint MOUSEEVENTF_VIRTUALDESK = 0x4000;
        private const int SM_XVIRTUALSCREEN = 76;
        private const int SM_YVIRTUALSCREEN = 77;
        private const int SM_CXVIRTUALSCREEN = 78;
        private const int SM_CYVIRTUALSCREEN = 79;
        private const int WheelDelta = 120;

        private static readonly int InputSize = Marshal.SizeOf(typeof(INPUT));
        private static readonly uint OwnProcessId = (uint)Process.GetCurrentProcess().Id;

        public bool TryGetCursor(out int x, out int y)
        {
            if (GetCursorPos(out var p))
            {
                x = p.X;
                y = p.Y;
                return true;
            }
            x = y = 0;
            return false;
        }

        public void Send(InputBatch batch)
        {
            if (batch == null || batch.Count == 0) return;
            bool swap = GetSystemMetrics(SM_SWAPBUTTON) != 0;
            var inputs = new INPUT[batch.Count];
            for (int i = 0; i < batch.Count; i++) inputs[i] = Convert(batch.Actions[i], swap);

            uint sent = SendInput((uint)inputs.Length, inputs, InputSize);
            if (sent != inputs.Length)
            {
                int err = Marshal.GetLastWin32Error();
                if (sent > 0) ReleasePressed(StillPressed(batch, (int)sent), swap);
                throw new InputException(DescribeError(err), err);
            }
        }

        /// <summary>
        /// 묶음 가운데 실제로 들어간 앞 sent개에서 누르고 아직 떼지 않은 키·버튼·글자를 뗄 묶음(나중에 누른 것부터).
        /// 들어가지 않은 뒷부분과 이미 뗀 것은 건드리지 않는다(사용자가 실제로 누르고 있는 키를 풀지 않게).
        /// </summary>
        internal static InputBatch StillPressed(InputBatch batch, int sent)
        {
            var down = new List<InputAction>();
            int n = Math.Min(Math.Max(0, sent), batch.Count);
            for (int i = 0; i < n; i++)
            {
                var a = batch.Actions[i];
                switch (a.Kind)
                {
                    case InputActionKind.KeyDown:
                    case InputActionKind.ButtonDown:
                        down.Add(a);
                        break;
                    case InputActionKind.KeyUp:
                        RemoveLast(down, InputActionKind.KeyDown, a.A);
                        break;
                    case InputActionKind.ButtonUp:
                        RemoveLast(down, InputActionKind.ButtonDown, a.A);
                        break;
                    case InputActionKind.Char:
                        if (a.B == 0) down.Add(a);
                        else RemoveLast(down, InputActionKind.Char, a.A);
                        break;
                }
            }
            var ups = new InputBatch();
            for (int i = down.Count - 1; i >= 0; i--)
            {
                var d = down[i];
                if (d.Kind == InputActionKind.KeyDown) ups.KeyUp(d.A);
                else if (d.Kind == InputActionKind.ButtonDown) ups.ButtonUp((ClickButton)d.A);
                else ups.Actions.Add(new InputAction(InputActionKind.Char, d.A, 1));
            }
            return ups;
        }

        private static void RemoveLast(List<InputAction> down, InputActionKind kind, int a)
        {
            for (int i = down.Count - 1; i >= 0; i--)
                if (down[i].Kind == kind && down[i].A == a) { down.RemoveAt(i); return; }
        }

        /// <summary>떼기 묶음을 보내 본다(눌린 채 남지 않게). 실패는 무시한다.</summary>
        private static void ReleasePressed(InputBatch ups, bool swap)
        {
            if (ups.Count == 0) return;
            var inputs = new INPUT[ups.Count];
            for (int i = 0; i < ups.Count; i++) inputs[i] = Convert(ups.Actions[i], swap);
            SendInput((uint)inputs.Length, inputs, InputSize);
        }

        public bool IsOwnWindowAt(int x, int y)
        {
            IntPtr h = WindowFromPoint(new POINT { X = x, Y = y });
            if (h == IntPtr.Zero) return false;
            GetWindowThreadProcessId(h, out uint pid);
            return pid == OwnProcessId;
        }

        public bool IsOwnWindowForeground()
        {
            IntPtr h = GetForegroundWindow();
            if (h == IntPtr.Zero) return false;
            GetWindowThreadProcessId(h, out uint pid);
            return pid == OwnProcessId;
        }

        public bool IsOnScreen(int x, int y) => OnAnyMonitor(x, y);

        /// <summary>이 화면 좌표(픽셀)가 어느 모니터 안인가. 모니터들을 감싼 사각형 안이어도 모니터 사이 빈 곳이면 거짓.</summary>
        public static bool OnAnyMonitor(int x, int y) => MonitorFromPoint(new POINT { X = x, Y = y }, 0 /*MONITOR_DEFAULTTONULL*/) != IntPtr.Zero;

        public bool AnyModifierDown()
        {
            return IsDown(0x10) || IsDown(0x11) || IsDown(0x12) || IsDown(0x5B) || IsDown(0x5C);
        }

        private static bool IsDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

        internal static string DescribeError(int err)
        {
            if (err == 5)
                return "입력을 보낼 수 없습니다. 화면이 잠겼거나 보안 화면(UAC 등)이 떠 있을 수 있습니다.";
            return $"입력을 보내지 못했습니다(Windows 오류 {err}). 화면 잠금·보안 화면이거나, 받는 창이 관리자 권한일 수 있습니다.";
        }

        private static INPUT Convert(InputAction a, bool swapButtons)
        {
            var input = new INPUT();
            switch (a.Kind)
            {
                case InputActionKind.MoveTo:
                    input.type = INPUT_MOUSE;
                    input.U.mi.dx = ToAbsolute(a.A, GetSystemMetrics(SM_XVIRTUALSCREEN), GetSystemMetrics(SM_CXVIRTUALSCREEN));
                    input.U.mi.dy = ToAbsolute(a.B, GetSystemMetrics(SM_YVIRTUALSCREEN), GetSystemMetrics(SM_CYVIRTUALSCREEN));
                    input.U.mi.dwFlags = MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK;
                    input.U.mi.dwExtraInfo = InjectSignature;
                    break;

                case InputActionKind.ButtonDown:
                case InputActionKind.ButtonUp:
                    input.type = INPUT_MOUSE;
                    input.U.mi.dwFlags = ButtonFlag((ClickButton)a.A, a.Kind == InputActionKind.ButtonDown, swapButtons);
                    input.U.mi.dwExtraInfo = InjectSignature;
                    break;

                case InputActionKind.Wheel:
                    input.type = INPUT_MOUSE;
                    input.U.mi.mouseData = unchecked((uint)(a.A * WheelDelta));
                    input.U.mi.dwFlags = MOUSEEVENTF_WHEEL;
                    input.U.mi.dwExtraInfo = InjectSignature;
                    break;

                case InputActionKind.KeyDown:
                case InputActionKind.KeyUp:
                {
                    input.type = INPUT_KEYBOARD;
                    uint sc = MapVirtualKeyW((uint)a.A, MAPVK_VK_TO_VSC_EX);
                    bool extended = IsExtendedKey(a.A) || (sc & 0xFF00) == 0xE000;
                    input.U.ki.wVk = (ushort)a.A;
                    input.U.ki.wScan = (ushort)(sc & 0xFF);
                    input.U.ki.dwFlags = (extended ? KEYEVENTF_EXTENDEDKEY : 0)
                                       | (a.Kind == InputActionKind.KeyUp ? KEYEVENTF_KEYUP : 0);
                    input.U.ki.dwExtraInfo = InjectSignature;
                    break;
                }

                case InputActionKind.Char:
                    input.type = INPUT_KEYBOARD;
                    input.U.ki.wVk = 0;
                    input.U.ki.wScan = (ushort)a.A;
                    input.U.ki.dwFlags = KEYEVENTF_UNICODE | (a.B != 0 ? KEYEVENTF_KEYUP : 0);
                    input.U.ki.dwExtraInfo = InjectSignature;
                    break;
            }
            return input;
        }

        /// <summary>
        /// 물리 픽셀 좌표를 SendInput 정규화 좌표(0~65535, 가상 데스크톱 기준)로 바꾼다.
        /// Windows가 (n × 폭) / 65536으로 되돌릴 때 같은 픽셀이 나오도록 1을 더한다(AutoHotkey와 같은 방식).
        /// </summary>
        internal static int ToAbsolute(int coord, int origin, int size)
        {
            if (size <= 1) return 0;
            long d = (long)coord - origin;
            if (d < 0) d = 0;
            if (d > size - 1) d = size - 1;
            long n = d * 65536 / size + 1;
            return (int)Math.Min(65535, n);
        }

        private static uint ButtonFlag(ClickButton b, bool down, bool swap)
        {
            // '왼쪽'은 주 버튼을 뜻한다. 왼손잡이 설정(버튼 바꿈)이면 SendInput의 왼쪽이 보조 버튼이 되므로 바꿔 보낸다.
            if (swap && b != ClickButton.Middle) b = b == ClickButton.Left ? ClickButton.Right : ClickButton.Left;
            switch (b)
            {
                case ClickButton.Left: return down ? MOUSEEVENTF_LEFTDOWN : MOUSEEVENTF_LEFTUP;
                case ClickButton.Right: return down ? MOUSEEVENTF_RIGHTDOWN : MOUSEEVENTF_RIGHTUP;
                default: return down ? MOUSEEVENTF_MIDDLEDOWN : MOUSEEVENTF_MIDDLEUP;
            }
        }

        private static bool IsExtendedKey(int vk)
        {
            switch (vk)
            {
                case 0x21: case 0x22: case 0x23: case 0x24: // PageUp PageDown End Home
                case 0x25: case 0x26: case 0x27: case 0x28: // 방향키
                case 0x2C: case 0x2D: case 0x2E:            // PrintScreen Insert Delete
                case 0x5B: case 0x5C: case 0x5D:            // Win Win Apps
                case 0x6F: case 0x90:                       // Num / , NumLock
                case 0xA3: case 0xA5:                       // 오른쪽 Ctrl·Alt
                case 0xAD: case 0xAE: case 0xAF:            // 볼륨
                case 0xB0: case 0xB1: case 0xB2: case 0xB3: // 미디어
                    return true;
                default:
                    return false;
            }
        }

        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(POINT p);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(POINT p, uint flags);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
    }
}
