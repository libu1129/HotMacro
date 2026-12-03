using System;

namespace HotMacro.Model
{
    /// <summary>매크로의 동작 하나. 실행할 때는 Clone으로 떼어 낸 사본을 쓴다.</summary>
    public sealed class MacroStep : Observable
    {
        public const int MaxHoldMs = 60_000;
        public const int MaxTextLength = 10_000;
        public const int MaxWheelNotches = 100;

        private StepKind _kind = StepKind.Click;
        private ClickButton _button = ClickButton.Left;
        private int _clickCount = 1;
        private PositionMode _position = PositionMode.Current;
        private int _x;
        private int _y;
        private bool _returnCursor;
        private int _holdMs;
        private KeyCombo _key;
        private string _text = "";
        private int _wheelNotches = -3;
        private int? _delayMs;
        private int _lastCustomDelayMs = 500;
        private int _number;

        public StepKind Kind { get => _kind; set { if (Set(ref _kind, value)) Refresh(); } }
        public ClickButton Button { get => _button; set { if (Set(ref _button, value)) Refresh(); } }

        /// <summary>1=한 번, 2=더블클릭, 3=세 번.</summary>
        public int ClickCount { get => _clickCount; set { if (Set(ref _clickCount, Clamp(value, 1, 3))) Refresh(); } }

        public PositionMode Position { get => _position; set { if (Set(ref _position, value)) Refresh(); } }
        public int X { get => _x; set { if (Set(ref _x, value)) Refresh(); } }
        public int Y { get => _y; set { if (Set(ref _y, value)) Refresh(); } }

        /// <summary>지정 좌표·시작 위치에서 클릭한 뒤 커서를 원래 자리로 돌려놓는다.</summary>
        public bool ReturnCursor { get => _returnCursor; set { if (Set(ref _returnCursor, value)) Refresh(); } }

        /// <summary>버튼·키를 누르고 있는 시간(ms). 0이면 바로 뗀다.</summary>
        public int HoldMs { get => _holdMs; set { if (Set(ref _holdMs, Clamp(value, 0, MaxHoldMs))) Refresh(); } }

        public KeyCombo Key { get => _key; set { if (Set(ref _key, value)) Refresh(); } }

        public string Text
        {
            get => _text;
            set
            {
                var v = value ?? "";
                if (v.Length > MaxTextLength) v = v.Substring(0, MaxTextLength);
                if (Set(ref _text, v)) Refresh();
            }
        }

        /// <summary>휠 칸 수. 양수는 위로(화면 위쪽), 음수는 아래로.</summary>
        public int WheelNotches
        {
            get => _wheelNotches;
            set
            {
                int v = Clamp(value, -MaxWheelNotches, MaxWheelNotches);
                if (v == 0) v = -1;
                if (Set(ref _wheelNotches, v))
                {
                    OnPropertyChanged(nameof(WheelUp));
                    OnPropertyChanged(nameof(WheelAmount));
                    Refresh();
                }
            }
        }

        /// <summary>이 동작 뒤 기다리는 시간(ms). null이면 매크로 기본 간격.</summary>
        public int? DelayMs
        {
            get => _delayMs;
            set
            {
                int? v = value.HasValue ? Clamp(value.Value, Macro.MinIntervalMs, Macro.MaxIntervalMs) : (int?)null;
                if (v.HasValue) _lastCustomDelayMs = v.Value;
                if (Set(ref _delayMs, v))
                {
                    OnPropertyChanged(nameof(UseDefaultDelay));
                    OnPropertyChanged(nameof(CustomDelayMs));
                    Refresh();
                }
            }
        }

        // ---- 화면 편의 속성(저장하지 않음) ----

        /// <summary>목록 순번(1부터). Macro가 매긴다.</summary>
        public int Number { get => _number; internal set => Set(ref _number, value); }

        public bool WheelUp
        {
            get => _wheelNotches > 0;
            set => WheelNotches = (value ? 1 : -1) * Math.Abs(_wheelNotches);
        }

        public int WheelAmount
        {
            get => Math.Abs(_wheelNotches);
            set => WheelNotches = (_wheelNotches > 0 ? 1 : -1) * Clamp(value, 1, MaxWheelNotches);
        }

        public bool UseDefaultDelay
        {
            get => !_delayMs.HasValue;
            set => DelayMs = value ? (int?)null : _lastCustomDelayMs;
        }

        /// <summary>직접 정한 대기(ms). 기본 간격을 쓰는 중이면 마지막에 정했던 값.</summary>
        public int CustomDelayMs
        {
            get => _delayMs ?? _lastCustomDelayMs;
            set => DelayMs = value;
        }

        /// <summary>목록에 보일 한 줄 요약.</summary>
        public string Summary
        {
            get
            {
                switch (_kind)
                {
                    case StepKind.Click:
                        return $"{ButtonName(_button)} {ClickName(_clickCount)} · {PositionName()}"
                             + (_holdMs > 0 ? $" · {TimeText.Format(_holdMs)} 누름" : "")
                             + (_returnCursor && _position != PositionMode.Current ? " · 커서 되돌림" : "");
                    case StepKind.Move:
                        return "마우스 이동 · " + PositionName();
                    case StepKind.Key:
                        return "키 " + (_key.IsEmpty ? "(정하지 않음)" : _key.Display)
                             + (_holdMs > 0 ? $" · {TimeText.Format(_holdMs)} 누름" : "");
                    case StepKind.Text:
                        return "글자 입력 · " + (_text.Length == 0 ? "(비어 있음)" : "“" + Shorten(_text, 24) + "”");
                    case StepKind.Wheel:
                        return $"휠 {(_wheelNotches > 0 ? "위로" : "아래로")} {Math.Abs(_wheelNotches)}칸 · {PositionName()}";
                    default:
                        return _kind.ToString();
                }
            }
        }

        /// <summary>목록 오른쪽에 보일 대기 시간.</summary>
        public string DelayText => _delayMs.HasValue ? TimeText.Format(_delayMs.Value) : "기본";

        /// <summary>종류 이름(아이콘 옆 글자).</summary>
        public string KindName
        {
            get
            {
                switch (_kind)
                {
                    case StepKind.Click: return "클릭";
                    case StepKind.Move: return "이동";
                    case StepKind.Key: return "키";
                    case StepKind.Text: return "글자";
                    case StepKind.Wheel: return "휠";
                    default: return "";
                }
            }
        }

        /// <summary>위치가 '그때의 커서'가 아니라 정해진 자리인가(커서 되돌리기를 쓸 수 있는가).</summary>
        public bool HasTargetPosition => _position != PositionMode.Current;

        /// <summary>화면 읽기 프로그램 등이 읽을 이름.</summary>
        public override string ToString() => $"{_number}번 동작: {Summary}, 다음까지 {DelayText}";

        public bool NeedsStartPoint => _position == PositionMode.StartPoint
            && (_kind == StepKind.Click || _kind == StepKind.Move || _kind == StepKind.Wheel);

        public MacroStep Clone()
        {
            return new MacroStep
            {
                _kind = _kind,
                _button = _button,
                _clickCount = _clickCount,
                _position = _position,
                _x = _x,
                _y = _y,
                _returnCursor = _returnCursor,
                _holdMs = _holdMs,
                _key = _key,
                _text = _text,
                _wheelNotches = _wheelNotches,
                _delayMs = _delayMs,
                _lastCustomDelayMs = _lastCustomDelayMs,
            };
        }

        private string PositionName()
        {
            switch (_position)
            {
                case PositionMode.Current: return "현재 커서 위치";
                case PositionMode.StartPoint: return "시작할 때 커서 위치";
                default: return $"({_x}, {_y})";
            }
        }

        private void Refresh()
        {
            OnPropertyChanged(nameof(HasTargetPosition));
            OnPropertyChanged(nameof(Summary));
            OnPropertyChanged(nameof(DelayText));
            OnPropertyChanged(nameof(KindName));
        }

        internal static string ButtonName(ClickButton b)
            => b == ClickButton.Left ? "왼쪽" : b == ClickButton.Right ? "오른쪽" : "가운데";

        private static string ClickName(int n) => n == 1 ? "클릭" : n == 2 ? "더블클릭" : "세 번 클릭";

        private static string Shorten(string s, int max)
        {
            s = s.Replace("\r\n", "⏎").Replace('\n', '⏎').Replace('\r', '⏎').Replace('\t', '→');
            return s.Length <= max ? s : s.Substring(0, max) + "…";
        }

        internal static int Clamp(int v, int min, int max) => v < min ? min : v > max ? max : v;
    }
}
