using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;

namespace HotMacro.Model
{
    public enum RunState { Idle, CountingDown, Running }

    /// <summary>단축키 하나에 묶인 동작 목록.</summary>
    public sealed class Macro : Observable
    {
        public const int MinIntervalMs = 1;
        public const int MaxIntervalMs = 86_400_000; // 24시간
        public const int MaxRepeatCount = 1_000_000_000;

        private string _id = NewId();
        private string _name = "새 매크로";
        private bool _enabled = true;
        private KeyCombo _hotkey;
        private int _intervalMs = 100;
        private RepeatMode _repeat = RepeatMode.UntilStopped;
        private int _repeatCount = 10;

        // 실행 중 상태(저장하지 않음)
        private RunState _state;
        private int _countdown;
        private long _doneCount;
        private string _hotkeyProblem;
        private string _lastResult;

        public Macro()
        {
            Steps = new ObservableCollection<MacroStep>();
            Steps.CollectionChanged += OnStepsChanged;
        }

        /// <summary>저장할 값이 바뀌었다(이름·단축키·단계 등). 실행 상태 변화는 알리지 않는다.</summary>
        public event EventHandler Changed;

        public string Id { get => _id; set => _id = string.IsNullOrEmpty(value) ? NewId() : value; }
        public string Name { get => _name; set { if (Set(ref _name, value ?? "")) Touch(); } }
        public bool Enabled { get => _enabled; set { if (Set(ref _enabled, value)) { OnPropertyChanged(nameof(HeaderText)); Touch(); } } }
        public KeyCombo Hotkey { get => _hotkey; set { if (Set(ref _hotkey, value)) { OnPropertyChanged(nameof(HotkeyText)); OnPropertyChanged(nameof(HeaderText)); Touch(); } } }

        public int IntervalMs
        {
            get => _intervalMs;
            set
            {
                if (Set(ref _intervalMs, MacroStep.Clamp(value, MinIntervalMs, MaxIntervalMs)))
                {
                    OnPropertyChanged(nameof(IntervalText));
                    OnPropertyChanged(nameof(RateText));
                    Touch();
                }
            }
        }

        public RepeatMode Repeat { get => _repeat; set { if (Set(ref _repeat, value)) Touch(); } }
        public int RepeatCount { get => _repeatCount; set { if (Set(ref _repeatCount, MacroStep.Clamp(value, 1, MaxRepeatCount))) Touch(); } }

        public ObservableCollection<MacroStep> Steps { get; }

        // ---- 실행 상태 ----

        public RunState State
        {
            get => _state;
            set
            {
                if (Set(ref _state, value))
                {
                    OnPropertyChanged(nameof(IsRunning));
                    OnPropertyChanged(nameof(IsActive));
                    OnPropertyChanged(nameof(StatusText));
                    OnPropertyChanged(nameof(HeaderText));
                }
            }
        }

        /// <summary>실제로 입력을 보내는 중.</summary>
        public bool IsRunning => _state == RunState.Running;

        /// <summary>카운트다운 중이거나 실행 중.</summary>
        public bool IsActive => _state != RunState.Idle;

        public int Countdown { get => _countdown; set { if (Set(ref _countdown, value)) { OnPropertyChanged(nameof(StatusText)); OnPropertyChanged(nameof(HeaderText)); } } }

        /// <summary>이번 실행에서 끝낸 반복 횟수.</summary>
        public long DoneCount { get => _doneCount; set { if (Set(ref _doneCount, value)) { OnPropertyChanged(nameof(StatusText)); OnPropertyChanged(nameof(HeaderText)); } } }

        /// <summary>단축키를 등록하지 못한 이유. 없으면 null.</summary>
        public string HotkeyProblem
        {
            get => _hotkeyProblem;
            set { if (Set(ref _hotkeyProblem, value)) { OnPropertyChanged(nameof(HasHotkeyProblem)); OnPropertyChanged(nameof(HeaderText)); } }
        }

        public bool HasHotkeyProblem => !string.IsNullOrEmpty(_hotkeyProblem);

        /// <summary>마지막 실행 결과 한 줄(멈춘 까닭 등).</summary>
        public string LastResult { get => _lastResult; set { if (Set(ref _lastResult, value)) { OnPropertyChanged(nameof(StatusText)); OnPropertyChanged(nameof(HeaderText)); } } }

        public string HotkeyText => _hotkey.IsEmpty ? "단축키 없음" : _hotkey.Display;

        /// <summary>편집 화면 제목 아래 한 줄: 지금 상태와 켜는 법.</summary>
        public string HeaderText
        {
            get
            {
                if (_state != RunState.Idle)
                    return StatusText + (_hotkey.IsEmpty || !_enabled ? "" : $" · {_hotkey.Display}을(를) 다시 누르면 멈춤");
                if (HasHotkeyProblem) return "단축키 문제: " + _hotkeyProblem;
                string head = _lastResult ?? "대기 중";
                if (!_enabled) return head + " · 꺼 둠(단축키가 듣지 않음)";
                return _hotkey.IsEmpty
                    ? head + " · 단축키가 없어 창의 시작 버튼으로만 켭니다"
                    : head + $" · {_hotkey.Display}을(를) 누르면 시작";
            }
        }
        public string IntervalText => TimeText.Format(_intervalMs);
        public string RateText => TimeText.Rate(_intervalMs);

        public string StatusText
        {
            get
            {
                switch (_state)
                {
                    case RunState.CountingDown: return $"{_countdown}초 뒤 시작";
                    case RunState.Running:
                        return _repeat == RepeatMode.Count
                            ? $"실행 중 · {_doneCount:N0} / {_repeatCount:N0}번"
                            : $"실행 중 · {_doneCount:N0}번째";
                    default: return _lastResult ?? "대기";
                }
            }
        }

        /// <summary>목록 둘째 줄 요약. 예: "동작 3개 · 100ms 간격 · 멈출 때까지".</summary>
        public string Summary
        {
            get
            {
                string steps = Steps.Count == 0 ? "동작 없음"
                    : Steps.Count == 1 ? Steps[0].Summary
                    : $"동작 {Steps.Count}개";
                string rep = _repeat == RepeatMode.UntilStopped ? "멈출 때까지" : $"{_repeatCount:N0}번";
                return $"{steps} · {TimeText.Format(_intervalMs)} 간격 · {rep}";
            }
        }

        public bool NeedsStartPoint => Steps.Any(s => s.NeedsStartPoint);

        /// <summary>화면 읽기 프로그램 등이 읽을 이름.</summary>
        public override string ToString() => $"{_name}, {HotkeyText}, {Summary}";

        /// <summary>실행용 사본. 실행 중에 편집해도 돌고 있는 매크로는 영향받지 않는다.</summary>
        public Macro CloneForRun()
        {
            var m = new Macro
            {
                _id = _id,
                _name = _name,
                _enabled = _enabled,
                _hotkey = _hotkey,
                _intervalMs = _intervalMs,
                _repeat = _repeat,
                _repeatCount = _repeatCount,
            };
            foreach (var s in Steps) m.Steps.Add(s.Clone());
            return m;
        }

        /// <summary>'복제' 버튼용 사본(새 Id, 단축키 없음).</summary>
        public Macro Duplicate(string newName)
        {
            var m = CloneForRun();
            m._id = NewId();
            m._name = newName;
            m._hotkey = KeyCombo.None;
            return m;
        }

        private void OnStepsChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.OldItems != null)
                foreach (MacroStep s in e.OldItems) s.PropertyChanged -= OnStepPropertyChanged;
            if (e.NewItems != null)
                foreach (MacroStep s in e.NewItems) s.PropertyChanged += OnStepPropertyChanged;
            if (e.Action == NotifyCollectionChangedAction.Reset)
                foreach (var s in Steps) { s.PropertyChanged -= OnStepPropertyChanged; s.PropertyChanged += OnStepPropertyChanged; }
            for (int i = 0; i < Steps.Count; i++) Steps[i].Number = i + 1;
            OnPropertyChanged(nameof(NeedsStartPoint));
            Touch();
        }

        private void OnStepPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            // 화면용 파생 속성은 저장 대상이 아니다.
            switch (e.PropertyName)
            {
                case nameof(MacroStep.Summary):
                case nameof(MacroStep.DelayText):
                case nameof(MacroStep.KindName):
                case nameof(MacroStep.WheelUp):
                case nameof(MacroStep.WheelAmount):
                case nameof(MacroStep.UseDefaultDelay):
                case nameof(MacroStep.CustomDelayMs):
                case nameof(MacroStep.Number):
                case nameof(MacroStep.HasTargetPosition):
                    return;
            }
            Touch();
        }

        private void Touch()
        {
            OnPropertyChanged(nameof(Summary));
            Changed?.Invoke(this, EventArgs.Empty);
        }

        private static string NewId() => Guid.NewGuid().ToString("N");
    }
}
