using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using HotMacro.Model;

namespace HotMacro.Views
{
    /// <summary>창이 하는 일 중 화면 밖(단축키·실행·트레이·좌표 고르기)에 기대는 부분.</summary>
    public interface IMacroHost
    {
        void StartOrStopFromWindow(Macro macro);
        void StopAll();
        void HotkeysChanged();
        void HotkeyCaptureChanged(bool capturing);
        void RecordingChanged(bool recording);
        bool TryPickPoint(out int x, out int y);
        bool TryGetCursor(out int x, out int y);
        void OpenSettings();
        bool IsOnScreen(int x, int y);
    }

    /// <summary>주 화면의 상태와 동작.</summary>
    public sealed class MainViewModel : Observable
    {
        private static readonly int[] DefaultHotkeyVks = { 0x75, 0x76, 0x78 }; // F6 F7 F9
        private readonly IMacroHost _host;
        private Macro _selectedMacro;
        private MacroStep _selectedStep;
        private string _statusMessage;
        private bool _isRecording;
        private Macro _recordingMacro;
        private int _recordedCount;
        private string _stopAllProblem;
        private bool _capturingKey;
        private string _saveProblem;
        private string _updateNotice;
        private bool _isUpdating;

        public MainViewModel(AppSettings settings, IMacroHost host)
        {
            Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _host = host;
            if (Settings.Macros.Count > 0)
                SelectedMacro = Settings.Macros[Math.Max(0, Math.Min(Settings.SelectedIndex, Settings.Macros.Count - 1))];
            Settings.Macros.CollectionChanged += (s, e) => OnPropertyChanged(nameof(HasMacros));
            Settings.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(AppSettings.RecordHotkey)) OnPropertyChanged(nameof(RecordHint));
                if (e.PropertyName == nameof(AppSettings.StopAllHotkey)) OnPropertyChanged(nameof(StopAllText));
            };
        }

        public AppSettings Settings { get; }
        public ObservableCollection<Macro> Macros => Settings.Macros;
        public bool HasMacros => Settings.Macros.Count > 0;

        public Macro SelectedMacro
        {
            get => _selectedMacro;
            set
            {
                if (_selectedMacro == value) return;
                if (_isRecording) IsRecording = false;
                if (_undoStep != null) SetUndo(null, null, 0); // 다른 매크로로 옮기면 되돌리기는 버린다
                _selectedMacro = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasSelection));
                SelectedStep = value?.Steps.FirstOrDefault();
                int i = value == null ? -1 : Settings.Macros.IndexOf(value);
                if (i >= 0 && i != Settings.SelectedIndex)
                {
                    Settings.SelectedIndex = i;
                    Settings.MarkDirty();
                }
            }
        }

        public bool HasSelection => _selectedMacro != null;

        public MacroStep SelectedStep
        {
            get => _selectedStep;
            set
            {
                if (_selectedStep == value) return;
                if (_selectedStep != null) _selectedStep.PropertyChanged -= OnSelectedStepChanged;
                _selectedStep = value;
                if (_selectedStep != null) _selectedStep.PropertyChanged += OnSelectedStepChanged;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasStep));
                OnPropertyChanged(nameof(KeyConflictText));
                OnPropertyChanged(nameof(PositionWarningText));
            }
        }

        private void OnSelectedStepChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MacroStep.Key) || e.PropertyName == nameof(MacroStep.Kind))
                OnPropertyChanged(nameof(KeyConflictText));
            if (e.PropertyName == nameof(MacroStep.X) || e.PropertyName == nameof(MacroStep.Y)
                || e.PropertyName == nameof(MacroStep.Position) || e.PropertyName == nameof(MacroStep.Kind))
                OnPropertyChanged(nameof(PositionWarningText));
        }

        /// <summary>고른 동작의 정한 좌표가 지금 어느 모니터에도 없으면 그 경고(실행하면 그 동작은 건너뛴다).</summary>
        public string PositionWarningText
        {
            get
            {
                var s = _selectedStep;
                if (s == null || s.Position != PositionMode.Fixed || _host == null) return null;
                if (s.Kind != StepKind.Click && s.Kind != StepKind.Wheel && s.Kind != StepKind.Move) return null;
                return _host.IsOnScreen(s.X, s.Y) ? null
                    : "⚠ 지금 어느 화면에도 없는 좌표입니다(모니터 구성이 바뀌었을 수 있음). 이대로면 이 동작은 건너뜁니다.";
            }
        }

        /// <summary>모니터 구성이 바뀌었다.</summary>
        public void RefreshPositionWarning() => OnPropertyChanged(nameof(PositionWarningText));

        /// <summary>
        /// 고른 '키' 동작의 키가 HotMacro 단축키와 같으면 그 경고. 매크로가 보낸 키도 단축키로 잡혀
        /// 그 매크로가 켜지거나 꺼지고, 모두 멈춤이면 모든 매크로가 멈춘다(일부러 이어 쓰는 경우도 있어 막지는 않는다).
        /// </summary>
        public string KeyConflictText
        {
            get
            {
                var s = _selectedStep;
                if (s == null || s.Kind != StepKind.Key || s.Key.IsEmpty) return null;
                if (s.Key == Settings.StopAllHotkey && _stopAllProblem == null)
                    return "⚠ 모두 멈춤 단축키와 같아서, 이 키를 보내면 모든 매크로가 멈춥니다.";
                foreach (var m in Settings.Macros)
                {
                    // 걸리지 않은 단축키(다른 프로그램과 겹침 등)는 보내도 반응하지 않으므로 경고하지 않는다.
                    if (!m.Enabled || m.Hotkey != s.Key || m.HasHotkeyProblem) continue;
                    return m == _selectedMacro
                        ? "⚠ 이 매크로의 단축키와 같아서, 이 키를 보내면 이 매크로가 스스로 멈춥니다."
                        : $"⚠ '{m.Name}' 매크로의 단축키와 같아서, 이 키를 보내면 그 매크로가 켜지거나 꺼집니다.";
                }
                return null;
            }
        }

        /// <summary>단축키·켜 둠이 바뀌었다(창이 단축키를 다시 걸 때 부른다).</summary>
        public void RefreshKeyConflict() => OnPropertyChanged(nameof(KeyConflictText));

        public bool HasStep => _selectedStep != null;

        // 바로 전에 지운 동작 하나(되돌리기용)
        private Macro _undoMacro;
        private MacroStep _undoStep;
        private int _undoIndex;

        /// <summary>지금 고른 매크로에서 바로 전에 지운 동작을 되살릴 수 있다.</summary>
        public bool CanUndoDelete => _undoStep != null && _undoMacro == _selectedMacro && Settings.Macros.Contains(_undoMacro);

        private void SetUndo(Macro m, MacroStep s, int index)
        {
            if (_undoMacro != null) _undoMacro.Steps.CollectionChanged -= OnUndoStepsChanged;
            _undoMacro = m;
            _undoStep = s;
            _undoIndex = index;
            if (_undoMacro != null) _undoMacro.Steps.CollectionChanged += OnUndoStepsChanged;
            OnPropertyChanged(nameof(CanUndoDelete));
        }

        // 지운 뒤 같은 매크로에 동작을 더하거나 옮기거나 또 지우면 '원래 자리'가 흔들리므로 되돌리기를 버린다.
        private void OnUndoStepsChanged(object sender, NotifyCollectionChangedEventArgs e) => SetUndo(null, null, 0);

        /// <summary>창 아래 상태 줄의 글.</summary>
        public string StatusMessage { get => _statusMessage; set => Set(ref _statusMessage, value); }

        public string StopAllText => _capturingKey ? "키 고르는 중 · 단축키 잠시 풀림"
            : Settings.StopAllHotkey.IsEmpty ? "모두 멈춤 단축키 없음"
            : _stopAllProblem != null ? "⚠ 모두 멈춤(" + Settings.StopAllHotkey.Display + ") 안 걸림"
            : "모두 멈춤: " + Settings.StopAllHotkey.Display;

        /// <summary>모두 멈춤 단축키를 걸지 못한 까닭(없으면 null). 상태 줄 오른쪽에 계속 보인다.</summary>
        public string StopAllProblem
        {
            get => _stopAllProblem;
            set
            {
                if (!Set(ref _stopAllProblem, value)) return;
                OnPropertyChanged(nameof(StopAllText));
                OnPropertyChanged(nameof(HasStopAllProblem));
            }
        }

        public bool HasStopAllProblem => _stopAllProblem != null;

        /// <summary>키 고르는 칸이 키를 받는 중(그동안 전역 단축키는 풀려 있다).</summary>
        public bool IsCapturingKey
        {
            get => _capturingKey;
            set { if (Set(ref _capturingKey, value)) OnPropertyChanged(nameof(StopAllText)); }
        }

        /// <summary>설정을 저장하지 못한 까닭(없으면 null). 다음 저장이 될 때까지 상태 줄에 남는다.</summary>
        public string SaveProblem { get => _saveProblem; set => Set(ref _saveProblem, value); }

        /// <summary>새 버전 알림 글(없으면 null). 상태 줄 왼쪽에 [업데이트]·나중에와 함께 보인다.</summary>
        public string UpdateNotice { get => _updateNotice; set => Set(ref _updateNotice, value); }

        /// <summary>업데이트를 받는 중(그동안 [업데이트]·나중에를 막는다).</summary>
        public bool IsUpdating { get => _isUpdating; set => Set(ref _isUpdating, value); }

        public string RecordHint => Settings.RecordHotkey.IsEmpty
            ? "설정에서 위치 기록 단축키를 정하세요."
            : $"다른 창에서 {Settings.RecordHotkey.Display}을(를) 누를 때마다 그 자리 왼쪽 클릭이 더해집니다.";

        public bool IsRecording
        {
            get => _isRecording;
            set
            {
                if (value && _selectedMacro == null) value = false;
                if (!Set(ref _isRecording, value)) return;
                _recordingMacro = value ? _selectedMacro : null;
                _recordedCount = 0;
                if (value)
                    StatusMessage = Settings.RecordHotkey.IsEmpty
                        ? "위치 기록 단축키가 없습니다. 설정에서 정하세요."
                        : $"위치 기록 중 — {Settings.RecordHotkey.Display}을(를) 누르면 지금 커서 자리가 클릭 동작으로 더해집니다. 끝나면 '기록 끝'.";
                else
                    StatusMessage = "위치 기록을 끝냈습니다.";
                _host?.RecordingChanged(value);
            }
        }

        // ---- 매크로 ----

        public void AddMacro()
        {
            var m = new Macro
            {
                Name = NextName("매크로 "),
                Hotkey = FreeDefaultHotkey(),
                IntervalMs = 100,
            };
            m.Steps.Add(new MacroStep { Kind = StepKind.Click });
            Settings.Macros.Add(m);
            SelectedMacro = m;
            _host?.HotkeysChanged();
            StatusMessage = m.Hotkey.IsEmpty
                ? "새 매크로를 만들었습니다. 단축키를 정하세요."
                : $"새 매크로를 만들었습니다. {m.Hotkey.Display}로 켜고 끕니다.";
        }

        public void DuplicateMacro()
        {
            var src = _selectedMacro;
            if (src == null) return;
            var copy = src.Duplicate(src.Name + " 복사본");
            Settings.Macros.Insert(Settings.Macros.IndexOf(src) + 1, copy);
            SelectedMacro = copy;
            StatusMessage = "복제했습니다. 복사본은 단축키가 비어 있습니다.";
        }

        public void DeleteMacro()
        {
            var m = _selectedMacro;
            if (m == null) return;
            int i = Settings.Macros.IndexOf(m);
            Settings.Macros.Remove(m);
            SelectedMacro = Settings.Macros.Count == 0 ? null : Settings.Macros[Math.Min(i, Settings.Macros.Count - 1)];
            _host?.HotkeysChanged();
            StatusMessage = $"'{m.Name}'을(를) 지웠습니다.";
        }

        public void MoveMacro(int delta)
        {
            var m = _selectedMacro;
            if (m == null) return;
            int i = Settings.Macros.IndexOf(m);
            int j = i + delta;
            if (j < 0 || j >= Settings.Macros.Count) return;
            Settings.Macros.Move(i, j);
            Settings.SelectedIndex = j;
            Settings.MarkDirty();
        }

        // ---- 동작 ----

        public void AddStep(StepKind kind)
        {
            var m = _selectedMacro;
            if (m == null) return;
            var step = new MacroStep { Kind = kind };
            switch (kind)
            {
                case StepKind.Move:
                    step.Position = PositionMode.Fixed;
                    if (_host != null && _host.TryGetCursor(out int x, out int y)) { step.X = x; step.Y = y; }
                    break;
                case StepKind.Wheel:
                    step.WheelNotches = -3;
                    break;
            }
            InsertStep(m, step);
            StatusMessage = kind == StepKind.Key ? "'보낼 키' 칸을 누른 뒤 키를 누르세요."
                : kind == StepKind.Text ? "보낼 글자를 적으세요."
                : null;
        }

        public void DuplicateStep()
        {
            var m = _selectedMacro;
            var s = _selectedStep;
            if (m == null || s == null) return;
            InsertStep(m, s.Clone());
        }

        public void DeleteStep()
        {
            var m = _selectedMacro;
            var s = _selectedStep;
            if (m == null || s == null) return;
            int i = m.Steps.IndexOf(s);
            m.Steps.Remove(s);
            SelectedStep = m.Steps.Count == 0 ? null : m.Steps[Math.Min(i, m.Steps.Count - 1)];
            SetUndo(m, s, i);
            StatusMessage = "동작을 지웠습니다 · 방금 지운 하나는 '되돌리기'(Ctrl+Z)로 살릴 수 있습니다.";
        }

        /// <summary>바로 전에 지운 동작 하나를 원래 자리에 되살린다(그 사이 같은 매크로의 동작 목록이 바뀌었으면 못 함).</summary>
        public void UndoDeleteStep()
        {
            if (!CanUndoDelete) return;
            var m = _undoMacro;
            var s = _undoStep;
            int at = Math.Min(Math.Max(0, _undoIndex), m.Steps.Count);
            SetUndo(null, null, 0);
            m.Steps.Insert(at, s);
            SelectedStep = s;
            StatusMessage = "지운 동작을 되살렸습니다.";
        }

        public void MoveStep(int delta)
        {
            var m = _selectedMacro;
            var s = _selectedStep;
            if (m == null || s == null) return;
            int i = m.Steps.IndexOf(s);
            int j = i + delta;
            if (j < 0 || j >= m.Steps.Count) return;
            m.Steps.Move(i, j);
        }

        /// <summary>위치 기록 단축키가 눌렸다: 기록 중인 매크로에 그 자리 왼쪽 클릭을 더한다.</summary>
        public string AddRecordedPoint(int x, int y)
        {
            var m = _recordingMacro;
            if (!_isRecording || m == null) return null;
            var step = new MacroStep { Kind = StepKind.Click, Position = PositionMode.Fixed, X = x, Y = y };
            m.Steps.Add(step);
            if (m == _selectedMacro) SelectedStep = step;
            _recordedCount++;
            string text = $"기록 {_recordedCount}: ({x}, {y})";
            StatusMessage = text + $" — '{m.Name}'의 {m.Steps.Count}번째 동작";
            return text;
        }

        public void PickPointForSelectedStep()
        {
            var s = _selectedStep;
            if (s == null || _host == null) return;
            if (_host.TryPickPoint(out int x, out int y))
            {
                s.X = x;
                s.Y = y;
                s.Position = PositionMode.Fixed;
                StatusMessage = $"좌표를 ({x}, {y})로 정했습니다.";
            }
            else
            {
                StatusMessage = "좌표 고르기를 그만뒀습니다.";
            }
        }

        public void StartOrStop()
        {
            if (_selectedMacro != null) _host?.StartOrStopFromWindow(_selectedMacro);
        }

        private void InsertStep(Macro m, MacroStep step)
        {
            int at = _selectedStep == null ? m.Steps.Count : m.Steps.IndexOf(_selectedStep) + 1;
            if (at <= 0 || at > m.Steps.Count) at = m.Steps.Count;
            m.Steps.Insert(at, step);
            SelectedStep = step;
        }

        private string NextName(string prefix)
        {
            for (int n = Settings.Macros.Count + 1; ; n++)
            {
                string name = prefix + n;
                if (Settings.Macros.All(m => m.Name != name)) return name;
            }
        }

        private KeyCombo FreeDefaultHotkey()
        {
            foreach (int vk in DefaultHotkeyVks)
            {
                var k = new KeyCombo(KeyMods.None, vk);
                if (k == Settings.StopAllHotkey || k == Settings.RecordHotkey) continue;
                if (Settings.Macros.All(m => m.Hotkey != k)) return k;
            }
            return KeyCombo.None;
        }
    }
}
