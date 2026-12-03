using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace HotMacro.Views.Controls
{
    /// <summary>
    /// 숫자만 받는 입력 칸. 입력은 Enter나 포커스를 잃을 때 반영하고, 잘못 쓰면 이전 값으로 돌린다.
    /// ↑/↓로 1씩(Shift면 10씩) 바꾼다.
    /// </summary>
    public class NumberBox : TextBox
    {
        public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
            nameof(Value), typeof(double), typeof(NumberBox),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, e) => ((NumberBox)d).ShowValue()));

        public static readonly DependencyProperty MinimumProperty = DependencyProperty.Register(
            nameof(Minimum), typeof(double), typeof(NumberBox), new PropertyMetadata(0.0));

        public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
            nameof(Maximum), typeof(double), typeof(NumberBox), new PropertyMetadata(1_000_000_000.0));

        public static readonly DependencyProperty DecimalsProperty = DependencyProperty.Register(
            nameof(Decimals), typeof(int), typeof(NumberBox), new PropertyMetadata(0, (d, e) => ((NumberBox)d).ShowValue()));

        public NumberBox()
        {
            InputMethod.SetIsInputMethodEnabled(this, false);
            HorizontalContentAlignment = HorizontalAlignment.Right;
            DataObject.AddPastingHandler(this, OnPaste);
            ShowValue();
        }

        public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
        public double Minimum { get => (double)GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
        public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
        public int Decimals { get => (int)GetValue(DecimalsProperty); set => SetValue(DecimalsProperty, value); }

        /// <summary>사용자가 값을 바꿔 반영했다.</summary>
        public event EventHandler Committed;

        protected override void OnPreviewTextInput(TextCompositionEventArgs e)
        {
            foreach (char c in e.Text)
            {
                bool ok = char.IsDigit(c) || (c == '.' && Decimals > 0) || (c == '-' && Minimum < 0);
                if (!ok) { e.Handled = true; return; }
            }
            base.OnPreviewTextInput(e);
        }

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            if (e.Key == Key.Enter) { Commit(); SelectAll(); e.Handled = true; return; }
            if (e.Key == Key.Escape) { ShowValue(); SelectAll(); e.Handled = true; return; }
            if (e.Key == Key.Up || e.Key == Key.Down)
            {
                Commit();
                double step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 10 : 1;
                SetFromUser(Value + (e.Key == Key.Up ? step : -step));
                SelectAll();
                e.Handled = true;
                return;
            }
            base.OnPreviewKeyDown(e);
        }

        protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
        {
            base.OnGotKeyboardFocus(e);
            SelectAll();
        }

        protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            // 처음 누를 때 전체 선택이 풀리지 않게 한다.
            if (!IsKeyboardFocusWithin)
            {
                Focus();
                e.Handled = true;
            }
            base.OnPreviewMouseLeftButtonDown(e);
        }

        protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
        {
            Commit();
            base.OnLostKeyboardFocus(e);
        }

        private void OnPaste(object sender, DataObjectPastingEventArgs e)
        {
            var text = e.DataObject.GetData(typeof(string)) as string;
            if (text == null || !TryParseFinite(text, out _))
                e.CancelCommand();
        }

        private void Commit()
        {
            if (!TryParseFinite(Text, out double v))
            {
                ShowValue();
                return;
            }
            SetFromUser(v);
        }

        /// <summary>
        /// 숫자로 읽는다. "NaN"·"Infinity"도 double로는 읽히는데, NaN은 최소·최대 비교를 모두 빠져나가
        /// 칸에는 NaN, 간격은 (int)NaN 때문에 1ms가 됐다. 그런 값은 받지 않는다.
        /// </summary>
        internal static bool TryParseFinite(string text, out double v)
        {
            string t = (text ?? "").Trim();
            if (t.Length > 0 && double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out v)
                && !double.IsNaN(v) && !double.IsInfinity(v))
                return true;
            v = 0;
            return false;
        }

        private void SetFromUser(double v)
        {
            v = Math.Round(v, Math.Max(0, Decimals));
            if (v < Minimum) v = Minimum;
            if (v > Maximum) v = Maximum;
            bool changed = !v.Equals(Value);
            Value = v;
            ShowValue();
            if (changed)
            {
                GetBindingExpression(ValueProperty)?.UpdateSource();
                Committed?.Invoke(this, EventArgs.Empty);
            }
        }

        private void ShowValue()
        {
            string fmt = Decimals > 0 ? "0." + new string('#', Decimals) : "0";
            string t = Value.ToString(fmt, CultureInfo.InvariantCulture);
            if (Text != t) Text = t;
        }
    }
}
