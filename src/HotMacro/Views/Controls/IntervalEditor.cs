using System;
using System.Windows;
using System.Windows.Controls;
using HotMacro.Model;

namespace HotMacro.Views.Controls
{
    /// <summary>시간 입력: 숫자 칸 + [ms][초][분]. 값은 밀리초(Milliseconds)로 주고받는다.</summary>
    public class IntervalEditor : StackPanel
    {
        public static readonly DependencyProperty MillisecondsProperty = DependencyProperty.Register(
            nameof(Milliseconds), typeof(int), typeof(IntervalEditor),
            new FrameworkPropertyMetadata(100, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                (d, e) => ((IntervalEditor)d).OnMillisecondsChanged()));

        private static readonly int[] Units = { 1, 1000, 60_000 };
        private static readonly string[] UnitNames = { "ms", "초", "분" };

        private readonly NumberBox _box;
        private readonly RadioButton[] _unitButtons = new RadioButton[3];
        private readonly string _group = "unit" + Guid.NewGuid().ToString("N");
        private int _unitIndex;
        private bool _updating;

        public IntervalEditor()
        {
            Orientation = Orientation.Horizontal;
            // 방향키로 단위 라디오를 옮기면 숫자 뜻이 1000배씩 바뀌므로 막는다(Tab·Space·마우스로만 바꾼다).
            System.Windows.Input.KeyboardNavigation.SetDirectionalNavigation(this, System.Windows.Input.KeyboardNavigationMode.None);
            _box = new NumberBox { Width = 72, Minimum = 0, Maximum = Macro.MaxIntervalMs, Margin = new Thickness(0, 0, 6, 0) };
            _box.Committed += (s, e) => FromBox();
            Children.Add(_box);

            for (int i = 0; i < 3; i++)
            {
                int index = i;
                var rb = new RadioButton
                {
                    Content = UnitNames[i],
                    GroupName = _group,
                    MinWidth = 34,
                    Padding = new Thickness(8, 3, 8, 3),
                };
                rb.SetResourceReference(StyleProperty, "Segment");
                rb.Checked += (s, e) => OnUnitPicked(index);
                _unitButtons[i] = rb;
                Children.Add(rb);
            }
            OnMillisecondsChanged();
            Loaded += (s, e) =>
            {
                string name = System.Windows.Automation.AutomationProperties.GetName(this);
                System.Windows.Automation.AutomationProperties.SetName(_box, string.IsNullOrEmpty(name) ? "시간 숫자" : name + " 숫자");
            };
        }

        public int Milliseconds { get => (int)GetValue(MillisecondsProperty); set => SetValue(MillisecondsProperty, value); }

        /// <summary>숫자 칸(접근성 이름 등을 붙일 때).</summary>
        public NumberBox Box => _box;

        private void OnMillisecondsChanged()
        {
            if (_updating) return;
            _updating = true;
            try
            {
                int ms = Milliseconds;
                _unitIndex = PickUnit(ms);
                _unitButtons[_unitIndex].IsChecked = true;
                ApplyBoxFormat();
                _box.Value = (double)ms / Units[_unitIndex];
            }
            finally
            {
                _updating = false;
            }
        }

        private void OnUnitPicked(int index)
        {
            if (_updating || index == _unitIndex) return;
            // 단위를 바꾸면 숫자는 그대로 두고 뜻을 바꾼다(5 + [초] = 5초).
            _unitIndex = index;
            ApplyBoxFormat();
            FromBox();
        }

        private void FromBox()
        {
            if (_updating) return;
            double ms = Math.Round(_box.Value * Units[_unitIndex]);
            if (ms < Macro.MinIntervalMs) ms = Macro.MinIntervalMs;
            if (ms > Macro.MaxIntervalMs) ms = Macro.MaxIntervalMs;
            _updating = true;
            try
            {
                Milliseconds = (int)ms;
                GetBindingExpression(MillisecondsProperty)?.UpdateSource();
                _box.Value = ms / Units[_unitIndex];
            }
            finally
            {
                _updating = false;
            }
        }

        private void ApplyBoxFormat()
        {
            _box.Decimals = _unitIndex == 0 ? 0 : 3;
            _box.Maximum = (double)Macro.MaxIntervalMs / Units[_unitIndex];
        }

        /// <summary>값에 맞는 단위: 1분의 배수면 분, 0.1초 단위로 떨어지는 1초 이상이면 초, 그 밖은 ms.</summary>
        internal static int PickUnit(int ms)
        {
            if (ms >= 60_000 && ms % 60_000 == 0) return 2;
            if (ms >= 1000 && ms % 100 == 0) return 1;
            return 0;
        }
    }
}
