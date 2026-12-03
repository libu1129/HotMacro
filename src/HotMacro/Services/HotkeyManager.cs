using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using HotMacro.Engine;
using HotMacro.Model;
using HotMacro.Native;

namespace HotMacro.Services
{
    /// <summary>
    /// 전역 단축키(RegisterHotKey)를 메시지 전용 창 하나에 건다.
    /// 등록·해제는 이 객체를 만든 화면 스레드에서만 한다(다른 스레드의 창에는 걸 수 없다).
    /// </summary>
    public sealed class HotkeyManager : IDisposable
    {
        private static readonly IntPtr HwndMessage = new IntPtr(-3);
        private readonly HwndSource _source;
        private readonly Dictionary<int, Action> _handlers = new Dictionary<int, Action>();
        private int _nextId = 1;

        public HotkeyManager()
        {
            var p = new HwndSourceParameters("HotMacroHotkeys")
            {
                ParentWindow = HwndMessage,
                WindowStyle = 0,
                Width = 0,
                Height = 0,
            };
            _source = new HwndSource(p);
            _source.AddHook(WndProc);
        }

        public int Count => _handlers.Count;

        /// <summary>단축키를 건다. 실패하면 false와 사용자에게 보일 까닭.</summary>
        public bool TryRegister(KeyCombo combo, Action onPressed, out string error)
        {
            error = null;
            if (combo.IsEmpty) { error = "단축키가 비어 있습니다."; return false; }
            int id = _nextId++;
            if (_nextId > 0xBFFF) _nextId = 1;
            uint mods = (uint)combo.Mods | NativeMethods.MOD_NOREPEAT;
            if (!NativeMethods.RegisterHotKey(_source.Handle, id, mods, (uint)combo.Vk))
            {
                int err = Marshal.GetLastWin32Error();
                error = Describe(err, combo);
                return false;
            }
            _handlers[id] = onPressed;
            return true;
        }

        public void UnregisterAll()
        {
            foreach (int id in _handlers.Keys) NativeMethods.UnregisterHotKey(_source.Handle, id);
            _handlers.Clear();
        }

        internal static string Describe(int err, KeyCombo combo)
        {
            switch (err)
            {
                case NativeMethods.ERROR_HOTKEY_ALREADY_REGISTERED:
                    return $"{combo.Display}은(는) 다른 프로그램이 이미 쓰고 있습니다. 다른 키를 고르세요.";
                case 1459:
                    return "이 환경(대화형 화면이 없는 세션·서비스)에서는 단축키를 걸 수 없습니다.";
                default:
                    return $"{combo.Display}을(를) 단축키로 걸지 못했습니다(Windows 오류 {err}).";
            }
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg != NativeMethods.WM_HOTKEY) return IntPtr.Zero;
            int id = wParam.ToInt32();
            if (!_handlers.TryGetValue(id, out var handler)) return IntPtr.Zero;
            handled = true;

            // Alt가 든 단축키: Alt를 뗄 때 앞 창의 메뉴 막대가 열리지 않게 빈 키를 하나 끼워 둔다.
            int mods = (int)((long)lParam & 0xFFFF);
            if ((mods & (int)KeyMods.Alt) != 0) SendMenuMask();

            handler();
            return IntPtr.Zero;
        }

        /// <summary>할당되지 않은 가상 키 0xE8을 눌렀다 뗀다(AutoHotkey의 메뉴 가림 키와 같은 방식).</summary>
        private static void SendMenuMask()
        {
            try
            {
                new Win32InputSink().Send(new InputBatch().KeyDown(0xE8).KeyUp(0xE8));
            }
            catch (InputException)
            {
                // 잠금 화면 등에서는 보내지 못해도 해가 없다.
            }
        }

        public void Dispose()
        {
            UnregisterAll();
            _source.RemoveHook(WndProc);
            _source.Dispose();
        }
    }
}
