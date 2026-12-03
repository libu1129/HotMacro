using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;

namespace HotMacro.Model
{
    /// <summary>설정 파일 하나에 담기는 모든 것.</summary>
    public sealed class AppSettings : Observable
    {
        public const int CurrentVersion = 1;

        private bool _topmost;
        private bool _minimizeToTray = true;
        private bool _showToasts = true;
        private KeyCombo _stopAllHotkey = new KeyCombo(KeyMods.None, 0x13); // Pause
        private KeyCombo _recordHotkey = new KeyCombo(KeyMods.None, 0x77);  // F8
        private int _startDelaySec = 3;
        private bool? _updateCheck;

        public AppSettings()
        {
            Macros = new ObservableCollection<Macro>();
            Macros.CollectionChanged += OnMacrosChanged;
        }

        /// <summary>저장할 값이 바뀌었다.</summary>
        public event EventHandler Changed;

        public bool Topmost { get => _topmost; set { if (Set(ref _topmost, value)) Touch(); } }
        public bool MinimizeToTray { get => _minimizeToTray; set { if (Set(ref _minimizeToTray, value)) Touch(); } }
        public bool ShowToasts { get => _showToasts; set { if (Set(ref _showToasts, value)) Touch(); } }

        /// <summary>모든 매크로를 멈추는 단축키(기본 Pause).</summary>
        public KeyCombo StopAllHotkey { get => _stopAllHotkey; set { if (Set(ref _stopAllHotkey, value)) Touch(); } }

        /// <summary>위치 기록 중에 지금 커서 위치를 단계로 더하는 단축키(기본 F8). 기록 중에만 등록한다.</summary>
        public KeyCombo RecordHotkey { get => _recordHotkey; set { if (Set(ref _recordHotkey, value)) Touch(); } }

        /// <summary>창의 시작 버튼으로 시작할 때 기다리는 초(0~10).</summary>
        public int StartDelaySec { get => _startDelaySec; set { if (Set(ref _startDelaySec, MacroStep.Clamp(value, 0, 10))) Touch(); } }

        /// <summary>하루 한 번 GitHub에서 새 버전을 확인할지. null이면 아직 묻지 않았다(처음 시작할 때 한 번 묻는다).</summary>
        public bool? UpdateCheck { get => _updateCheck; set { if (Set(ref _updateCheck, value)) Touch(); } }

        /// <summary>마지막으로 새 버전 확인에 성공한 때(UTC). 바꾼 뒤 MarkDirty로 저장한다.</summary>
        public DateTime? LastUpdateCheckUtc { get; set; }

        // 창 위치(물리 크기가 아닌 WPF 단위). NaN이면 처음 실행.
        public double WindowLeft { get; set; } = double.NaN;
        public double WindowTop { get; set; } = double.NaN;
        public double WindowWidth { get; set; } = 1060;
        public double WindowHeight { get; set; } = 690;
        public bool WindowMaximized { get; set; }

        public int SelectedIndex { get; set; }

        /// <summary>읽은 설정 파일의 형식 판(저장하지 않음). 이 판보다 크면 더 새 HotMacro가 만든 파일이다.</summary>
        public int LoadedVersion { get; set; } = CurrentVersion;

        public ObservableCollection<Macro> Macros { get; }

        /// <summary>창 위치처럼 바인딩 없이 바뀌는 값을 저장하도록 알린다.</summary>
        public void MarkDirty() => Changed?.Invoke(this, EventArgs.Empty);

        private void OnMacrosChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.OldItems != null)
                foreach (Macro m in e.OldItems) m.Changed -= OnMacroChanged;
            if (e.NewItems != null)
                foreach (Macro m in e.NewItems) m.Changed += OnMacroChanged;
            Touch();
        }

        private void OnMacroChanged(object sender, EventArgs e) => Touch();

        private void Touch() => Changed?.Invoke(this, EventArgs.Empty);

        /// <summary>처음 실행할 때의 기본 설정: F6으로 켜고 끄는 왼쪽 클릭 매크로 하나.</summary>
        public static AppSettings CreateDefault()
        {
            var s = new AppSettings();
            var m = new Macro
            {
                Name = "왼쪽 연속 클릭",
                Hotkey = new KeyCombo(KeyMods.None, 0x75), // F6
                IntervalMs = 100,
            };
            m.Steps.Add(new MacroStep { Kind = StepKind.Click });
            s.Macros.Add(m);
            return s;
        }
    }
}
