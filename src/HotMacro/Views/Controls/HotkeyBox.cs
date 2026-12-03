using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using HotMacro.Model;

namespace HotMacro.Views.Controls
{
    public enum HotkeyBoxMode
    {
        /// <summary>전역 단축키: 글자 키 단독·F12·Win 조합을 막는다.</summary>
        Hotkey,
        /// <summary>'키 입력' 단계: 수식키 단독만 빼고 무엇이든 받는다.</summary>
        KeyStep,
    }

    /// <summary>
    /// 눌러서 고르는 키 입력 칸. 칸을 마우스로 누르거나, 칸에 포커스가 있을 때 Enter·Space를 누르면 '키를 누르세요'가 뜨고
    /// 다음에 누른 키 조합을 받는다. Tab으로 지나가기만 해서는 받지 않는다.
    /// 받는 동안 앱은 전역 단축키를 모두 풀어 둔다(CaptureChanged).
    /// </summary>
    public class HotkeyBox : TextBox
    {
        public static readonly DependencyProperty ComboProperty = DependencyProperty.Register(
            nameof(Combo), typeof(KeyCombo), typeof(HotkeyBox),
            new FrameworkPropertyMetadata(KeyCombo.None, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                (d, e) => ((HotkeyBox)d).ShowCombo()));

        public static readonly DependencyProperty ModeProperty = DependencyProperty.Register(
            nameof(Mode), typeof(HotkeyBoxMode), typeof(HotkeyBox), new PropertyMetadata(HotkeyBoxMode.Hotkey));

        public static readonly DependencyProperty EmptyTextProperty = DependencyProperty.Register(
            nameof(EmptyText), typeof(string), typeof(HotkeyBox), new PropertyMetadata("없음 · 눌러서 정하기", (d, e) => ((HotkeyBox)d).ShowCombo()));

        /// <summary>키 받기를 시작하거나 끝냈다(true=시작).</summary>
        public static readonly RoutedEvent CaptureChangedEvent = EventManager.RegisterRoutedEvent(
            nameof(CaptureChanged), RoutingStrategy.Bubble, typeof(RoutedPropertyChangedEventHandler<bool>), typeof(HotkeyBox));

        /// <summary>고른 키를 받을 수 없어 거절했다(까닭은 RejectReason).</summary>
        public static readonly RoutedEvent RejectedEvent = EventManager.RegisterRoutedEvent(
            nameof(Rejected), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(HotkeyBox));

        private static readonly Brush PlaceholderBrush = new SolidColorBrush(Color.FromRgb(0x9C, 0xA3, 0xAF));
        private bool _capturing;

        static HotkeyBox()
        {
            PlaceholderBrush.Freeze();
        }

        public HotkeyBox()
        {
            IsReadOnly = true;
            IsReadOnlyCaretVisible = false;
            IsUndoEnabled = false;
            Cursor = Cursors.Hand;
            InputMethod.SetIsInputMethodEnabled(this, false);
            ContextMenu = null;
            ToolTip = "눌러서(또는 Enter) 바꾸기";
            ShowCombo();
        }

        public KeyCombo Combo { get => (KeyCombo)GetValue(ComboProperty); set => SetValue(ComboProperty, value); }
        public HotkeyBoxMode Mode { get => (HotkeyBoxMode)GetValue(ModeProperty); set => SetValue(ModeProperty, value); }
        public string EmptyText { get => (string)GetValue(EmptyTextProperty); set => SetValue(EmptyTextProperty, value); }
        public string RejectReason { get; private set; }
        public bool IsCapturing => _capturing;

        public event RoutedPropertyChangedEventHandler<bool> CaptureChanged
        {
            add => AddHandler(CaptureChangedEvent, value);
            remove => RemoveHandler(CaptureChangedEvent, value);
        }

        public event RoutedEventHandler Rejected
        {
            add => AddHandler(RejectedEvent, value);
            remove => RemoveHandler(RejectedEvent, value);
        }

        protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnPreviewMouseLeftButtonDown(e);
            if (!_capturing)
            {
                Focus();
                BeginCapture();
            }
            e.Handled = true;
        }

        protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
        {
            base.OnLostKeyboardFocus(e);
            if (_capturing) EndCapture(); // 다른 곳을 누르면 그만두기
        }

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            Key key = RealKey(e);
            if (!_capturing)
            {
                // 받는 중이 아니면 Tab 등은 보통대로 지나가고, Enter·Space만 받기를 시작한다.
                if ((key == Key.Enter || key == Key.Space) && Keyboard.Modifiers == ModifierKeys.None)
                {
                    BeginCapture();
                    e.Handled = true;
                }
                return;
            }

            e.Handled = true;
            if (e.IsRepeat) return; // 받기를 시작한 Enter·Space를 누르고 있어 들어오는 자동 반복은 무시
            if (key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None && Mode == HotkeyBoxMode.Hotkey)
            {
                EndCapture(); // 단축키 칸에서 Esc는 그만두기(Esc는 단축키로 쓸 수 없다)
                return;
            }
            if (key == Key.Snapshot) return; // Print Screen은 뗄 때만 들어온다(OnPreviewKeyUp).
            if (IsModifier(key))
            {
                ShowPartial(Keyboard.Modifiers);
                return;
            }
            Accept(key);
        }

        protected override void OnPreviewKeyUp(KeyEventArgs e)
        {
            if (!_capturing) return;
            e.Handled = true;
            Key key = RealKey(e);
            if (key == Key.Snapshot) { Accept(key); return; }
            if (IsModifier(key)) ShowPartial(Keyboard.Modifiers);
        }

        protected override void OnPreviewTextInput(TextCompositionEventArgs e) => e.Handled = true;

        private void BeginCapture()
        {
            if (_capturing) return;
            _capturing = true;
            ShowCombo();
            RaiseEvent(new RoutedPropertyChangedEventArgs<bool>(false, true, CaptureChangedEvent));
        }

        private void EndCapture()
        {
            if (!_capturing) return;
            _capturing = false;
            ShowCombo();
            RaiseEvent(new RoutedPropertyChangedEventArgs<bool>(true, false, CaptureChangedEvent));
        }

        private void Accept(Key key)
        {
            int vk = KeyInterop.VirtualKeyFromKey(key);
            if (vk == 0) return;
            var combo = new KeyCombo(ToMods(Keyboard.Modifiers), vk);
            if (Mode == HotkeyBoxMode.Hotkey)
            {
                string why = HotkeyRules.Check(combo);
                if (why != null)
                {
                    RejectReason = why;
                    RaiseEvent(new RoutedEventArgs(RejectedEvent));
                    ShowPartial(ModifierKeys.None);
                    return;
                }
            }
            RejectReason = null;
            Combo = combo;
            GetBindingExpression(ComboProperty)?.UpdateSource();
            EndCapture(); // 포커스는 칸에 남겨 Tab으로 이어 갈 수 있게 한다
        }

        private void ShowPartial(ModifierKeys mods)
        {
            var m = ToMods(mods);
            string prefix = "";
            if ((m & KeyMods.Ctrl) != 0) prefix += "Ctrl + ";
            if ((m & KeyMods.Alt) != 0) prefix += "Alt + ";
            if ((m & KeyMods.Shift) != 0) prefix += "Shift + ";
            if ((m & KeyMods.Win) != 0) prefix += "Win + ";
            Text = prefix + (Mode == HotkeyBoxMode.Hotkey ? "키를 누르세요 (Esc 그만두기)" : "보낼 키를 누르세요 (다른 곳을 눌러 그만두기)");
            Foreground = PlaceholderBrush;
        }

        private void ShowCombo()
        {
            if (_capturing)
            {
                ShowPartial(ModifierKeys.None);
                return;
            }
            var c = Combo;
            if (c.IsEmpty)
            {
                Text = EmptyText;
                Foreground = PlaceholderBrush;
            }
            else
            {
                Text = c.Display;
                ClearValue(ForegroundProperty);
            }
        }

        private static Key RealKey(KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.System: return e.SystemKey;
                case Key.ImeProcessed: return e.ImeProcessedKey;
                case Key.DeadCharProcessed: return e.DeadCharProcessedKey;
                default: return e.Key;
            }
        }

        private static bool IsModifier(Key k)
            => k == Key.LeftCtrl || k == Key.RightCtrl || k == Key.LeftAlt || k == Key.RightAlt
            || k == Key.LeftShift || k == Key.RightShift || k == Key.LWin || k == Key.RWin;

        private static KeyMods ToMods(ModifierKeys m)
        {
            var r = KeyMods.None;
            if ((m & ModifierKeys.Control) != 0) r |= KeyMods.Ctrl;
            if ((m & ModifierKeys.Alt) != 0) r |= KeyMods.Alt;
            if ((m & ModifierKeys.Shift) != 0) r |= KeyMods.Shift;
            if ((m & ModifierKeys.Windows) != 0) r |= KeyMods.Win;
            return r;
        }
    }
}
