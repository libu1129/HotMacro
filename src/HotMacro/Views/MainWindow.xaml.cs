using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using HotMacro.Engine;
using HotMacro.Model;
using HotMacro.Native;
using HotMacro.Services;
using Microsoft.Win32;

namespace HotMacro.Views
{
    /// <summary>
    /// 주 창. 단축키 등록·매크로 실행·트레이·자동 저장을 맡는다(IMacroHost).
    /// </summary>
    public partial class MainWindow : Window, IMacroHost
    {
        private readonly SettingsStore _store;
        private readonly AppSettings _settings;
        private readonly SingleInstance _single;
        private readonly MainViewModel _vm;
        private readonly DispatcherTimer _saveTimer;
        private readonly HashSet<Macro> _watched = new HashSet<Macro>();
        private HotkeyManager _hotkeys;
        private RunController _runs;
        private TrayIcon _tray;
        private bool _capturing;
        private bool _exiting;
        private bool _trayHintShown;
        private bool _startMaximized; // 위치를 확인한 뒤 OnSourceInitialized에서 건다
        private string _stopAllProblem;
        private readonly string _updatedFrom;

        /// <param name="updatedFrom">업데이트로 다시 시작했으면 앞 실행이 옮겨 둔 전 판 경로(창을 그린 뒤 지운다), 아니면 null.</param>
        public MainWindow(SettingsStore store, AppSettings settings, string loadNotice, SingleInstance single, string updatedFrom = null)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _single = single;
            _updatedFrom = updatedFrom;
            InitializeComponent();

            _vm = new MainViewModel(settings, this);
            View.DataContext = _vm;
            View.HotkeyCaptureChanged += HotkeyCaptureChanged;
            View.SettingsRequested += OpenSettings;
            View.UpdateRequested += () => InstallUpdate(confirmed: false);
            View.UpdateDismissed += DismissUpdateNotice;
            _vm.StatusMessage = loadNotice
                ?? (updatedFrom != null ? $"업데이트했습니다 · 이제 HotMacro {SystemTweaks.Version}입니다."
                                        : "준비됐습니다. 매크로의 단축키를 누르면 시작하고, 다시 누르면 멈춥니다.");
            EventHandler afterFirstRender = null;
            afterFirstRender = (s, e) =>
            {
                ContentRendered -= afterFirstRender;
                CleanupAfterUpdate(); // 새 판이 창을 그렸으니 전 판을 치운다
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_exiting) return;
                    // 설정 파일 문제(원본 사본 위치 포함)는 상태 줄 글이 곧 덮이므로 창이 뜬 뒤 한 번 상자로도 알린다.
                    if (loadNotice != null) MessageBox.Show(this, loadNotice, "HotMacro", MessageBoxButton.OK, MessageBoxImage.Information);
                    if (!_exiting) StartUpdateChecks();
                }), DispatcherPriority.ApplicationIdle);
            };
            ContentRendered += afterFirstRender;

            _saveTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(400) };
            _saveTimer.Tick += (s, e) => { _saveTimer.Stop(); SaveNow(); };

            RestorePlacement();
            Topmost = _settings.Topmost;
            // 창을 옮기거나 크기를 바꾸면 곧 저장한다(끝낼 때만 저장하면 강제 종료 때 잃는다).
            LocationChanged += (s, e) => PlacementChanged();
            SizeChanged += (s, e) => PlacementChanged();

            _settings.Changed += (s, e) => { _saveTimer.Stop(); _saveTimer.Start(); };
            _settings.PropertyChanged += OnSettingsPropertyChanged;
            _settings.Macros.CollectionChanged += OnMacrosChanged;
            foreach (var m in _settings.Macros) Watch(m);
        }

        // ---------------- 창 수명 ----------------

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            PlaceOnScreen(this, _startMaximized, Win32InputSink.OnAnyMonitor);
            _hotkeys = new HotkeyManager();
            bool highRes;
            using (var w = new PreciseWaiter()) highRes = w.IsHighResolution;
            _runs = new RunController(() => new Win32InputSink(), Dispatcher, needTimerResolution: !highRes);
            _runs.Notify += OnRunNotify;
            _runs.UnexpectedError += ex => SystemTweaks.LogError(_store.FolderPath, ex);
            _runs.ActiveChanged += UpdateRunningIndicators;

            try
            {
                // exe에 넣은 여러 크기 아이콘에서 알림 영역 크기(배율에 따라 16·20·24…)에 맞는 것을 고른다.
                var info = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/HotMacro.ico"));
                using (var stream = info.Stream)
                using (var icon = new System.Drawing.Icon(stream, System.Windows.Forms.SystemInformation.SmallIconSize))
                    _tray = new TrayIcon(icon, ShowFromTray, () => _runs.StopAll(), ExitApp);
            }
            catch (Exception)
            {
                _tray = null; // 알림 영역이 없는 환경
            }

            RefreshHotkeys();
            UpdateRunningIndicators();
            SystemEvents.SessionSwitch += OnSessionSwitch;
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
            _single?.ListenForActivation(() => Dispatcher.BeginInvoke(new Action(() =>
            {
                ShowFromTray();
                _single?.AcknowledgeActivation(); // 두 번째 실행은 이 알림까지 앞 창 권한을 쥐고 기다린다
            })));
        }

        private void PlacementChanged()
        {
            if (!IsLoaded || _exiting || WindowState == WindowState.Minimized) return;
            SavePlacement();
            _settings.MarkDirty();
        }

        protected override void OnStateChanged(EventArgs e)
        {
            base.OnStateChanged(e);
            if (WindowState != WindowState.Minimized) PlacementChanged();
            if (WindowState == WindowState.Minimized && _settings.MinimizeToTray && _tray != null && !_exiting)
            {
                Hide();
                if (!_trayHintShown && _settings.ShowToasts)
                {
                    _trayHintShown = true;
                    ToastWindow.ShowNearCursor("HotMacro는 알림 영역에서 계속 돕니다", true, 2200);
                }
            }
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (_updateCritical)
            {
                // 바꿔 끼운 새 판이 살아 있는지 보는 짧은 동안(1.5초 안)에 끝나면, 새 판이 곧바로 죽었을 때 되돌릴 수 없다: 그 뒤로 미룬다.
                e.Cancel = true;
                _exiting = false;
                _closeAfterUpdate = true;
                return;
            }
            // 숫자 칸에 쳐 놓고 Enter·Tab을 안 누른 값은 포커스를 잃을 때 반영되는데, 창을 X로 닫으면 그 알림이
            // 오지 않고 끝난다(.NET 4.8 WPF 실험). 포커스를 비워 지금 반영시킨 뒤 저장한다.
            System.Windows.Input.Keyboard.ClearFocus();
            _exiting = true;
            SavePlacement();
            base.OnClosing(e);
        }

        protected override void OnClosed(EventArgs e)
        {
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            _updateTimer?.Stop();
            _runs?.Shutdown();
            _hotkeys?.Dispose();
            _tray?.Dispose();
            ToastWindow.DisposeShared();
            _saveTimer.Stop();
            if (!SaveNow())
                MessageBox.Show("설정을 저장하지 못했습니다. 이번에 바꾼 내용이 사라질 수 있습니다.\n\n" + _vm.SaveProblem,
                    "HotMacro", MessageBoxButton.OK, MessageBoxImage.Warning);
            base.OnClosed(e);
            Application.Current?.Shutdown();
        }

        private void ExitApp()
        {
            _exiting = true;
            Close();
        }

        private void ShowFromTray()
        {
            if (!IsVisible) Show();
            if (WindowState == WindowState.Minimized) WindowState = _settings.WindowMaximized ? WindowState.Maximized : WindowState.Normal;
            Activate();
            Topmost = true;   // 앞으로 확실히 불러오기
            Topmost = _settings.Topmost;
            Focus();
        }

        // ---------------- 저장 ----------------

        private bool SaveNow()
        {
            try
            {
                // 이미 실패 중이면(읽기 전용 폴더 등) 기다리며 다시 해 보지 않는다: 창을 끄는 동안 화면이 멈칫하지 않게.
                _store.Save(_settings, _vm.SaveProblem == null ? 4 : 1);
                _vm.SaveProblem = null;
                return true;
            }
            catch (Exception ex)
            {
                _vm.SaveProblem = $"설정을 저장하지 못했습니다({_store.FilePath}): {ex.Message}";
                return false;
            }
        }

        private void RestorePlacement()
        {
            // 작은 화면(예: 1920x1080 150% 배율은 작업 영역 높이가 약 690)에서도 창이 작업 표시줄에 걸리지 않게 줄인다.
            var work = SystemParameters.WorkArea;
            Width = Math.Max(MinWidth, Math.Min(_settings.WindowWidth, work.Width));
            Height = Math.Max(MinHeight, Math.Min(_settings.WindowHeight, work.Height));
            double l = _settings.WindowLeft, t = _settings.WindowTop;
            bool onScreen = !double.IsNaN(l) && !double.IsNaN(t)
                && l + 80 > SystemParameters.VirtualScreenLeft
                && t + 40 > SystemParameters.VirtualScreenTop
                && l + 80 < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth
                && t + 40 < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight;
            if (onScreen)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = l;
                Top = t;
            }
            else
            {
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }
            // 최대화는 창이 만들어진 뒤(OnSourceInitialized) 위치를 확인하고 건다. 미리 걸면 그때 창 사각형이 이미
            // 최대화 사각형이라 복원 위치가 모니터 사이 빈 곳인지 알 수 없다(.NET 4.8 WPF에서 확인).
            _startMaximized = _settings.WindowMaximized;
        }

        /// <summary>
        /// 창이 만들어졌지만 아직 보이기 전(OnSourceInitialized)에 부른다. 저장한 위치가 모니터들을 감싼 사각형 안이지만
        /// 어느 모니터에도 없는 빈 곳(크기가 다른 모니터를 나란히 둔 경우 등)이면 주 모니터 작업 영역 가운데로 옮기고,
        /// 그다음에 최대화를 건다.
        /// </summary>
        internal static void PlaceOnScreen(Window w, bool maximize, Func<int, int, bool> onScreen)
        {
            if (w.WindowStartupLocation == WindowStartupLocation.Manual)
            {
                var hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
                if (hwnd != IntPtr.Zero && NativeMethods.GetWindowRect(hwnd, out var r)
                    && !TitleBarReachable(r.Left, r.Top, r.Right, onScreen))
                {
                    var work = SystemParameters.WorkArea;
                    w.Left = work.Left + Math.Max(0, (work.Width - w.Width) / 2);
                    w.Top = work.Top + Math.Max(0, (work.Height - w.Height) / 2);
                }
            }
            if (maximize) w.WindowState = WindowState.Maximized;
        }

        /// <summary>창 사각형(화면 픽셀)의 제목 줄 왼쪽 근처나 가운데 중 한 점이라도 모니터 안이면 끌어 옮길 수 있다.</summary>
        internal static bool TitleBarReachable(int left, int top, int right, Func<int, int, bool> onScreen)
        {
            int y = top + 10;
            return onScreen(left + 80, y) || onScreen(left + (right - left) / 2, y);
        }

        private void SavePlacement()
        {
            var r = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
            if (!r.IsEmpty && r.Width > 0)
            {
                _settings.WindowLeft = r.Left;
                _settings.WindowTop = r.Top;
                _settings.WindowWidth = r.Width;
                _settings.WindowHeight = r.Height;
            }
            _settings.WindowMaximized = KeepMaximized(WindowState, _settings.WindowMaximized);
        }

        /// <summary>최소화 중에는 최대화였는지 알 수 없으므로 앞서 저장한 값을 그대로 둔다(최대화한 채 최소화하고 끝내도 다음에 최대화로).</summary>
        internal static bool KeepMaximized(WindowState state, bool saved)
            => state == WindowState.Minimized ? saved : state == WindowState.Maximized;

        // ---------------- 단축키 ----------------

        private void OnSettingsPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            switch (e.PropertyName)
            {
                case nameof(AppSettings.Topmost):
                    Topmost = _settings.Topmost;
                    break;
                case nameof(AppSettings.StopAllHotkey):
                case nameof(AppSettings.RecordHotkey):
                    RefreshHotkeys();
                    break;
                case nameof(AppSettings.UpdateCheck):
                    UpdateCheckChanged();
                    break;
            }
        }

        private void OnMacrosChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            foreach (var m in RemovedMacros(e))
            {
                Unwatch(m);
                _runs?.Stop(m); // 지운 매크로가 계속 돌지 않게
            }
            foreach (var m in AddedMacros(e)) Watch(m);
            if (e.Action == NotifyCollectionChangedAction.Reset)
            {
                _runs?.StopAll();
                foreach (var m in _watched.ToList()) Unwatch(m);
                foreach (var m in _settings.Macros) Watch(m);
            }
            // 겹친 단축키는 목록 앞의 매크로가 가지므로 순서만 바뀌어도 다시 건다(돌던 매크로는 그대로).
            RefreshHotkeys();
        }

        /// <summary>
        /// 목록에서 빠진 매크로. 순서 바꾸기(▲▼)는 Move로 오는데 OldItems·NewItems에 그 매크로가 그대로 들어 있으므로
        /// 빠진 것으로 보면 안 된다(돌던 매크로가 멈췄다).
        /// </summary>
        internal static IEnumerable<Macro> RemovedMacros(NotifyCollectionChangedEventArgs e)
            => e.Action == NotifyCollectionChangedAction.Move || e.OldItems == null ? Enumerable.Empty<Macro>() : e.OldItems.Cast<Macro>();

        /// <summary>목록에 새로 든 매크로(순서 바꾸기는 빼고).</summary>
        internal static IEnumerable<Macro> AddedMacros(NotifyCollectionChangedEventArgs e)
            => e.Action == NotifyCollectionChangedAction.Move || e.NewItems == null ? Enumerable.Empty<Macro>() : e.NewItems.Cast<Macro>();

        private void Watch(Macro m)
        {
            if (_watched.Add(m)) m.PropertyChanged += OnMacroPropertyChanged;
        }

        private void Unwatch(Macro m)
        {
            if (_watched.Remove(m)) m.PropertyChanged -= OnMacroPropertyChanged;
        }

        private void OnMacroPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(Macro.Enabled) && sender is Macro off && !off.Enabled)
                _runs?.Stop(off); // 끄면 돌던 것도 멈춘다(끈 뒤에는 단축키로 멈출 수 없으므로)
            if (e.PropertyName == nameof(Macro.Hotkey) || e.PropertyName == nameof(Macro.Enabled)) RefreshHotkeys();
            else if (e.PropertyName == nameof(Macro.Name))
            {
                UpdateRunningIndicators();
                _vm.RefreshKeyConflict(); // 경고 글에 매크로 이름이 든다
            }
        }

        /// <summary>모든 전역 단축키를 풀고 지금 설정대로 다시 건다. 겹치거나 실패한 것은 매크로에 표시한다.</summary>
        public void RefreshHotkeys()
        {
            if (_hotkeys == null) return;
            try { RegisterAll(); }
            finally { _vm.RefreshKeyConflict(); } // 걸렸는지에 따라 '보낼 키' 경고가 달라진다
        }

        private void RegisterAll()
        {
            _hotkeys.UnregisterAll();
            foreach (var m in _settings.Macros) m.HotkeyProblem = null;
            _stopAllProblem = null;
            _vm.StopAllProblem = null;
            if (_capturing || _updateInstalling) return; // 키를 고르는 동안·업데이트하는 동안은 단축키를 모두 푼다

            var used = new Dictionary<KeyCombo, string>();
            bool Register(KeyCombo k, string owner, Action onPressed, Action<string> onProblem)
            {
                if (k.IsEmpty) return false;
                string rule = HotkeyRules.Check(k);
                if (rule != null) { onProblem(rule); return false; }
                if (used.TryGetValue(k, out string other)) { onProblem($"'{other}'와(과) 단축키({k.Display})가 겹칩니다."); return false; }
                if (!_hotkeys.TryRegister(k, onPressed, out string error)) { onProblem(error); return false; }
                used[k] = owner;
                return true;
            }

            Register(_settings.StopAllHotkey, "모두 멈춤", OnStopAllHotkey, p => _stopAllProblem = p);
            if (_vm.IsRecording)
                Register(_settings.RecordHotkey, "위치 기록", OnRecordHotkey,
                    p => _vm.StatusMessage = "위치 기록 단축키 문제: " + p);
            foreach (var m in _settings.Macros)
            {
                if (!m.Enabled) continue;
                var macro = m;
                Register(m.Hotkey, m.Name, () => _runs.ToggleFromHotkey(macro), p => macro.HotkeyProblem = p);
            }
            _vm.StopAllProblem = _stopAllProblem;
            if (_stopAllProblem != null) _vm.StatusMessage = "모두 멈춤 단축키 문제: " + _stopAllProblem;
        }

        public void HotkeysChanged() => RefreshHotkeys();

        public void HotkeyCaptureChanged(bool capturing)
        {
            if (capturing && _runs != null && _runs.AnyActive) _runs.StopAll();
            _capturing = capturing;
            _vm.IsCapturingKey = capturing;
            RefreshHotkeys();
        }

        private void OnStopAllHotkey()
        {
            if (_runs == null) return;
            if (_runs.AnyActive)
            {
                _runs.StopAll();
                _vm.StatusMessage = "모두 멈춤 단축키로 모든 매크로를 멈췄습니다.";
            }
            else if (_settings.ShowToasts)
            {
                ToastWindow.ShowNearCursor("돌고 있는 매크로가 없습니다", true, 1000);
            }
        }

        private void OnRecordHotkey()
        {
            if (!TryGetCursor(out int x, out int y)) return;
            string text = _vm.AddRecordedPoint(x, y);
            if (text != null && _settings.ShowToasts) ToastWindow.ShowNearCursor("● " + text, true, 1100);
        }

        public void RecordingChanged(bool recording) => RefreshHotkeys();

        // ---------------- 실행 ----------------

        public void StartOrStopFromWindow(Macro macro) => _runs?.ToggleFromWindow(macro, _settings.StartDelaySec);

        public void StopAll() => _runs?.StopAll();

        private void OnRunNotify(Macro m, string text, bool good)
        {
            _vm.StatusMessage = text;
            if (_settings.ShowToasts) ToastWindow.ShowNearCursor(text, good);
        }

        private void UpdateRunningIndicators()
        {
            int n = _runs?.ActiveCount ?? 0;
            Title = n > 0 ? $"HotMacro · 실행 중 {n}개" : "HotMacro";
            if (_tray != null)
            {
                string names = string.Join(", ", (_runs?.ActiveMacros ?? Enumerable.Empty<Macro>()).Select(m => m.Name));
                _tray.SetState(n, n > 0 ? "HotMacro · 실행 중: " + names : "HotMacro · 대기 중");
            }
        }

        // 모니터를 빼거나 배치를 바꾸면 정한 좌표가 화면 밖이 될 수 있다: 고른 동작의 경고를 다시 계산한다.
        private void OnDisplaySettingsChanged(object sender, EventArgs e)
            => Dispatcher.BeginInvoke(new Action(() => _vm?.RefreshPositionWarning()));

        public bool IsOnScreen(int x, int y) => Win32InputSink.OnAnyMonitor(x, y);

        private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            if (e.Reason != SessionSwitchReason.SessionLock && e.Reason != SessionSwitchReason.ConsoleDisconnect
                && e.Reason != SessionSwitchReason.RemoteDisconnect)
                return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_runs == null || !_runs.AnyActive) return;
                _runs.StopAll();
                _vm.StatusMessage = "화면이 잠기거나 연결이 끊겨 모든 매크로를 멈췄습니다.";
            }));
        }

        // ---------------- 좌표·설정 ----------------

        public bool TryPickPoint(out int x, out int y)
        {
            bool wasVisible = IsVisible;
            Hide();
            try
            {
                return PointPicker.TryPick(out x, out y);
            }
            finally
            {
                if (wasVisible)
                {
                    Show();
                    Activate();
                }
            }
        }

        public bool TryGetCursor(out int x, out int y) => new Win32InputSink().TryGetCursor(out x, out y);

        public void OpenSettings()
        {
            if (_updateInstalling || _exiting) return; // 업데이트 중에 연 모달 창이 끝내기와 겹치지 않게
            var vm = new SettingsViewModel(_settings, _store.FilePath, _store.IsPortable, SystemTweaks.IsElevated())
            {
                Problem = _stopAllProblem,
            };
            var w = new SettingsWindow(vm) { Owner = this, Topmost = Topmost };
            w.HotkeyCaptureChanged += HotkeyCaptureChanged;
            bool installAfterClose = false;
            w.CheckUpdateRequested += () => CheckUpdateFromSettings(w, vm, () => installAfterClose = true);
            w.RestartElevatedRequested += () =>
            {
                _saveTimer.Stop();
                SaveNow();
                if (SystemTweaks.RestartElevated())
                {
                    w.Close();
                    ExitApp();
                }
                else
                {
                    vm.Problem = "관리자 권한으로 다시 시작하지 않았습니다(사용자 계정 컨트롤에서 거절됨).";
                }
            };
            // 설정 창이 열려 있는 동안 생긴 단축키 문제를 보여 준다.
            PropertyChangedEventHandler onSettings = (s, e) =>
            {
                if (e.PropertyName == nameof(AppSettings.StopAllHotkey) || e.PropertyName == nameof(AppSettings.RecordHotkey))
                    vm.Problem = _stopAllProblem;
            };
            _settings.PropertyChanged += onSettings;
            try
            {
                w.ShowDialog();
            }
            finally
            {
                _settings.PropertyChanged -= onSettings;
            }
            // 설정 창의 '지금 확인'에서 업데이트하기로 했다: 설정 창이 닫힌 뒤에 한다(모달 창 안에서 주 창을 끝내지 않게).
            if (installAfterClose) InstallUpdate(confirmed: true);
        }
    }
}
