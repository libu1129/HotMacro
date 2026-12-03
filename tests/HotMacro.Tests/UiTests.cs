using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using HotMacro.Model;
using HotMacro.Views;

namespace HotMacro.Tests
{
    /// <summary>
    /// 화면을 창 없이 그림으로 뽑고(RenderTargetBitmap), 잘린 요소를 찾는다.
    /// 세션 0에서도 돈다. 실제 창 테두리·제목 줄은 그림에 없다.
    /// </summary>
    internal static class UiTests
    {
        private sealed class NullHost : IMacroHost
        {
            public void StartOrStopFromWindow(Macro macro) { }
            public void StopAll() { }
            public void HotkeysChanged() { }
            public void HotkeyCaptureChanged(bool capturing) { }
            public void RecordingChanged(bool recording) { }
            public bool TryPickPoint(out int x, out int y) { x = y = 0; return false; }
            public bool TryGetCursor(out int x, out int y) { x = 640; y = 360; return true; }
            public void OpenSettings() { }
            public Func<int, int, bool> OnScreen = (x, y) => true;
            public bool IsOnScreen(int x, int y) => OnScreen(x, y);
        }

        public static void RunAll(string outDir, bool aero2)
        {
            Directory.CreateDirectory(outDir);
            if (Application.Current == null) new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var res = Application.Current.Resources;
            if (aero2)
                res.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("/PresentationFramework.Aero2;V4.0.0.0;31bf3856ad364e35;component/themes/Aero2.NormalColor.xaml", UriKind.Relative),
                });
            res.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/HotMacro;component/Themes/Theme.xaml") });

            Console.WriteLine("[화면 그림·잘림 검사] → " + outDir);
            var shots = new List<(string name, Action<MainViewModel> arrange, double w, double h)>
            {
                ("1-main-click", vm => Select(vm, 1, 0), 1060, 690),
                ("2-step-key", vm => Select(vm, 1, 2), 1060, 690),
                ("1b-click-offscreen", vm => { Select(vm, 1, 0); vm.SelectedStep.X = 99999; }, 1060, 690),
                ("2b-step-key-conflict", vm => { Select(vm, 1, 2); vm.SelectedStep.Key = new KeyCombo(KeyMods.None, 0x75); }, 1060, 690),
                ("3-step-text", vm => Select(vm, 1, 1), 1060, 690),
                ("4-step-wheel-problem", vm => Select(vm, 2, 0), 1060, 690),
                ("5-running", vm => Select(vm, 0, 0), 1060, 690),
                ("6-recording", vm => { Select(vm, 1, 0); vm.IsRecording = true; }, 1060, 690),
                ("7-min-size-move", vm => Select(vm, 3, 1), 900, 520),
                ("7c-min-size-undo", vm => { Select(vm, 1, 1); vm.DeleteStep(); }, 900, 520),
                ("8-empty", vm => { vm.Settings.Macros.Clear(); vm.SelectedMacro = null; }, 1060, 690),
                // 1366x768 125% 배율 노트북의 작업 영역(약 1093x576)
                ("7b-small-laptop", vm => Select(vm, 1, 0), 1093, 576),
                // 새 버전 알림(상태 줄 왼쪽): 기본 크기·가장 작은 창·받는 중
                ("10-update-banner", vm => { Select(vm, 1, 0); vm.UpdateNotice = "새 버전(1.0.3)이 나왔습니다 · 지금 1.0.2"; }, 1060, 690),
                ("10b-update-banner-min", vm => { Select(vm, 3, 1); vm.UpdateNotice = "새 버전(1.0.3)이 나왔습니다 · 지금 1.0.2"; }, 900, 520),
                ("10c-updating", vm => { Select(vm, 1, 0); vm.UpdateNotice = "새 버전(1.0.3)을 받는 중…"; vm.IsUpdating = true; }, 1060, 690),
            };

            foreach (var shot in shots)
            {
                T.Run("그림 " + shot.name, () =>
                {
                    var vm = new MainViewModel(SampleSettings(), new NullHost { OnScreen = (x, y) => x < 50000 });
                    var view = new MainView();
                    // 창 없이 그리면 같은 이름의 라디오 묶음이 다른 화면과 한 묶음이 되므로 화면마다 이름을 달리한다.
                    UniquifyRadioGroups(view, shot.name);
                    view.DataContext = vm;
                    shot.arrange(vm);
                    vm.StatusMessage ??= "준비됐습니다. 매크로의 단축키를 누르면 시작하고, 다시 누르면 멈춥니다.";
                    foreach (double scale in new[] { 1.0, 1.5 })
                    {
                        var bmp = Render(view, shot.w, shot.h, scale);
                        if (scale == 1.0 && Math.Abs(view.ActualWidth - shot.w) > 0.5)
                            throw new Exception($"화면 배치 폭 {view.ActualWidth:F0}가 원하는 폭 {shot.w}과 다름");
                        Save(bmp, Path.Combine(outDir, $"{shot.name}@{(int)(scale * 100)}.png"));
                    }
                    var problems = FindClipping(view);
                    if (problems.Count > 0) throw new Exception("잘린 요소: " + string.Join(" ; ", problems));
                    foreach (var t in FindTrimmedText(view)) Console.WriteLine("       … 줄임표: " + t);
                    CheckRadioGroups(view);
                });
            }

            T.Run("정한 좌표가 어느 화면에도 없으면 경고", () =>
            {
                var host = new NullHost { OnScreen = (x, y) => x < 3000 };
                var vm = new MainViewModel(SampleSettings(), host);
                Select(vm, 1, 0);
                var st = vm.SelectedStep;
                st.Position = PositionMode.Fixed;
                st.X = 100; st.Y = 100;
                T.True(vm.PositionWarningText == null, "화면 안이면 없음");
                string seen = null;
                vm.PropertyChanged += (s, e) => { if (e.PropertyName == nameof(MainViewModel.PositionWarningText)) seen = vm.PositionWarningText; };
                st.X = 5000;
                T.True(seen != null && seen.Contains("건너뜁니다"), "화면 밖으로 바꾸면 경고: " + seen);
                st.Kind = StepKind.Wheel;
                T.True(vm.PositionWarningText != null, "휠도 경고");
                st.Kind = StepKind.Move;
                T.True(vm.PositionWarningText != null, "이동도 경고");
                st.Kind = StepKind.Key;
                T.True(vm.PositionWarningText == null, "키는 좌표를 안 씀");
                st.Kind = StepKind.Click;
                st.Position = PositionMode.Current;
                T.True(vm.PositionWarningText == null, "정한 좌표가 아니면 없음");
            });

            T.Run("보낼 키가 HotMacro 단축키와 같으면 경고", () =>
            {
                var vm = new MainViewModel(SampleSettings(), new NullHost());
                Select(vm, 1, 2);
                var st = vm.SelectedStep;
                T.Eq(StepKind.Key, st.Kind, "키 동작을 고름");
                string seen = null;
                vm.PropertyChanged += (s, e) => { if (e.PropertyName == nameof(MainViewModel.KeyConflictText)) seen = vm.KeyConflictText; };
                st.Key = new KeyCombo(KeyMods.None, 0x13);
                T.True(seen != null && seen.Contains("모두 멈춤"), "모두 멈춤 키: " + seen);
                st.Key = new KeyCombo(KeyMods.None, 0x75);
                T.True(vm.KeyConflictText != null && vm.KeyConflictText.Contains(vm.Settings.Macros[0].Name), "다른 매크로 단축키: " + vm.KeyConflictText);
                st.Key = new KeyCombo(KeyMods.None, 0x76);
                T.True(vm.KeyConflictText == null, "걸리지 않은 단축키(다른 프로그램이 씀)는 보내도 반응이 없으니 경고 안 함: " + vm.KeyConflictText);
                st.Key = vm.SelectedMacro.Hotkey;
                T.True(vm.KeyConflictText != null && vm.KeyConflictText.Contains("스스로"), "자기 단축키: " + vm.KeyConflictText);
                st.Key = new KeyCombo(KeyMods.Ctrl, 0x43);
                T.True(vm.KeyConflictText == null, "겹치지 않으면 없음");
            });

            T.Run("지운 동작 되돌리기: 원래 자리로, 다른 매크로를 고르면 버림", () =>
            {
                var vm = new MainViewModel(SampleSettings(), new NullHost());
                Select(vm, 1, 1);
                var m = vm.SelectedMacro;
                int before = m.Steps.Count;
                var victim = m.Steps[1];
                T.True(!vm.CanUndoDelete, "처음에는 되돌릴 것이 없음");
                vm.DeleteStep();
                T.Eq(before - 1, m.Steps.Count, "지움");
                T.True(vm.CanUndoDelete, "지운 뒤 되돌리기 가능");
                vm.UndoDeleteStep();
                T.Eq(before, m.Steps.Count, "되살림");
                T.True(ReferenceEquals(m.Steps[1], victim) && ReferenceEquals(vm.SelectedStep, victim), "원래 자리에 같은 동작, 골라 둠");
                T.True(!vm.CanUndoDelete, "한 번 되살리면 끝");
                T.Eq(2, victim.Number, "번호도 원래대로");
                vm.DeleteStep();
                vm.AddStep(StepKind.Click);
                T.True(!vm.CanUndoDelete, "지운 뒤 동작을 더하면 원래 자리가 흔들리므로 버림");
                vm.DeleteStep();
                Select(vm, 0, 0);
                T.True(!vm.CanUndoDelete, "다른 매크로를 고르면 버림");
                Select(vm, 1, 0);
                T.True(!vm.CanUndoDelete, "돌아와도 되살리지 않음");
            });

            T.Run("숫자 칸: 쳐 놓은 값은 포커스를 비우면 반영(창 닫기 때), NaN·무한은 받지 않음", () =>
            {
                var editor = new HotMacro.Views.Controls.IntervalEditor { Milliseconds = 100 };
                var w = new Window { Content = editor, Left = -20000, Top = -20000, Width = 400, Height = 120, ShowActivated = true };
                w.Show();
                try
                {
                    w.Activate();
                    var box = FindAll<HotMacro.Views.Controls.NumberBox>(editor).First();
                    box.Focus();
                    Flush();
                    T.True(box.IsKeyboardFocused, "숫자 칸에 포커스");
                    box.Text = "250"; // Enter 없이 쳐 놓은 값
                    Keyboard.ClearFocus();
                    Flush();
                    T.Eq(250, editor.Milliseconds, "포커스를 비우면 반영");

                    box.Focus();
                    Flush();
                    box.Text = "NaN";
                    Keyboard.ClearFocus();
                    Flush();
                    T.Eq(250, editor.Milliseconds, "NaN은 받지 않음");
                    T.Eq("250", box.Text, "칸은 앞 값으로");
                }
                finally { w.Close(); }
                double v;
                T.True(!HotMacro.Views.Controls.NumberBox.TryParseFinite("NaN", out v), "NaN");
                T.True(!HotMacro.Views.Controls.NumberBox.TryParseFinite("Infinity", out v), "무한");
                T.True(!HotMacro.Views.Controls.NumberBox.TryParseFinite(" ", out v), "빈 칸");
                T.True(HotMacro.Views.Controls.NumberBox.TryParseFinite(" 1.5 ", out v) && v == 1.5, "보통 숫자");
            });

            T.Run("간격 칸: Tab으로 단위 셋에 모두 닿고 방향키로는 단위가 안 바뀜", () =>
            {
                var first = new TextBox { Text = "앞" };
                var editor = new HotMacro.Views.Controls.IntervalEditor { Milliseconds = 100 };
                var last = new Button { Content = "뒤" };
                var panel = new StackPanel();
                panel.Children.Add(first);
                panel.Children.Add(editor);
                panel.Children.Add(last);
                var w = new Window { Content = panel, Left = -20000, Top = -20000, Width = 400, Height = 200, ShowActivated = true };
                w.Show();
                try
                {
                    w.Activate();
                    first.Focus();
                    Flush();
                    T.True(first.IsKeyboardFocused, "시작 칸에 포커스(세션 0 창에서 키보드 포커스가 되는지)");
                    var seen = new List<string>();
                    for (int i = 0; i < 8 && !last.IsKeyboardFocused; i++)
                    {
                        var cur = Keyboard.FocusedElement as UIElement;
                        cur?.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
                        Flush();
                        var f = Keyboard.FocusedElement;
                        seen.Add(f is RadioButton rb ? (string)rb.Content : f?.GetType().Name ?? "없음");
                    }
                    string path = string.Join(" → ", seen);
                    T.True(seen.Contains("ms") && seen.Contains("초") && seen.Contains("분"), "Tab 순서에 단위 셋이 다 있어야 함: " + path);

                    // 방향키(→)를 '초' 라디오에서 눌러도 단위가 바뀌지 않아야 한다.
                    var sec = FindAll<RadioButton>(editor).First(r => (string)r.Content == "초");
                    sec.Focus();
                    Flush();
                    var src = PresentationSource.FromVisual(sec);
                    var down = new KeyEventArgs(Keyboard.PrimaryDevice, src, 0, Key.Right) { RoutedEvent = Keyboard.KeyDownEvent };
                    sec.RaiseEvent(down);
                    Flush();
                    T.Eq(100, editor.Milliseconds, "방향키 뒤 값");
                    T.True(sec.IsKeyboardFocused, "방향키로 포커스가 옮겨 가지 않음");
                }
                finally
                {
                    w.Close();
                }
            });

            foreach (var variant in new[]
            {
                (name: "9-settings", check: (bool?)null, status: (string)null),
                (name: "9b-settings-update", check: (bool?)true, status: "GitHub가 잠시 확인을 막았습니다(호출 한도). 나중에 다시 해 보세요."),
            })
            {
                T.Run("그림 " + variant.name, () =>
                {
                    var settings = SampleSettings();
                    settings.UpdateCheck = variant.check;
                    var vm = new SettingsViewModel(settings, @"C:\Users\사용자\AppData\Roaming\HotMacro\settings.json", false, false)
                    {
                        Problem = null,
                        UpdateStatus = variant.status,
                    };
                    // 창 그대로 화면 밖에 띄우고 안쪽(글꼴 등을 창에서 물려받은 상태)을 그린다.
                    var w = new SettingsWindow(vm) { Left = -20000, Top = -20000, ShowActivated = false };
                    w.Show();
                    try
                    {
                        var body = w.Body;
                        double h = Math.Ceiling(body.ActualHeight + body.Margin.Top + body.Margin.Bottom);
                        var root = (FrameworkElement)VisualTreeHelper.GetChild(w, 0);
                        foreach (double scale in new[] { 1.0, 1.5 })
                            Save(Render(root, root.ActualWidth, h, scale), Path.Combine(outDir, $"{variant.name}@{(int)(scale * 100)}.png"));
                        var problems = FindClipping(body);
                        if (problems.Count > 0) throw new Exception("잘린 요소: " + string.Join(" ; ", problems));
                        var box = FindAll<CheckBox>(body).FirstOrDefault(c => (c.Content as string)?.Contains("새 버전 확인") == true);
                        T.True(box != null && box.IsChecked == (variant.check == true), "확인 여부 칸이 설정과 같음(아직 안 물었으면 꺼짐)");
                    }
                    finally
                    {
                        w.Close();
                    }
                });
            }

            T.Run("설정 창 확인 칸: 켜고 끄면 설정이 바뀌고 저장 알림", () =>
            {
                var settings = SampleSettings();
                int changed = 0;
                settings.Changed += (s, e) => changed++;
                var vm = new SettingsViewModel(settings, @"C:\x\settings.json", false, false);
                T.True(!vm.UpdateCheckOn, "아직 안 물음은 꺼진 것으로");
                vm.UpdateCheckOn = true;
                T.Eq(true, settings.UpdateCheck, "켬");
                vm.UpdateCheckOn = false;
                T.Eq(false, settings.UpdateCheck, "끔");
                T.Eq(2, changed, "바꿀 때마다 저장 알림");
            });
        }

        /// <summary>라디오 묶음 이름 뒤에 화면마다 다른 꼬리를 붙인다(논리 트리를 돈다).</summary>
        private static void UniquifyRadioGroups(DependencyObject root, string suffix)
        {
            foreach (var child in LogicalTreeHelper.GetChildren(root))
            {
                if (child is RadioButton rb && !string.IsNullOrEmpty(rb.GroupName)) rb.GroupName += "_" + suffix;
                if (child is DependencyObject d) UniquifyRadioGroups(d, suffix);
            }
        }

        /// <summary>보이는 라디오 묶음마다 켜진 것이 하나인지 본다(바인딩 값과 화면이 어긋나지 않는지).</summary>
        private static void CheckRadioGroups(DependencyObject root)
        {
            var groups = new Dictionary<DependencyObject, List<RadioButton>>();
            Walk(root, d =>
            {
                if (d is RadioButton rb && rb.IsEnabled)
                {
                    var parent = VisualTreeHelper.GetParent(rb);
                    if (!groups.TryGetValue(parent, out var list)) groups[parent] = list = new List<RadioButton>();
                    list.Add(rb);
                }
                return true;
            });
            foreach (var g in groups.Values)
            {
                int on = g.Count(r => r.IsChecked == true);
                if (g.Count >= 2 && on == 0 && !(g[0].GroupName is string name && name.Length > 0 && GroupHasCheckedElsewhere(root, name)))
                    throw new Exception("켜진 라디오가 없는 묶음: " + string.Join("/", g.Select(r => r.Content)));
                if (on > 1) throw new Exception("둘 이상 켜진 묶음: " + string.Join("/", g.Select(r => r.Content)));
            }
        }

        private static bool GroupHasCheckedElsewhere(DependencyObject root, string groupName)
        {
            bool found = false;
            Walk(root, d =>
            {
                if (d is RadioButton rb && rb.GroupName == groupName && rb.IsChecked == true) found = true;
                return !found;
            });
            return found;
        }

        private static List<TE> FindAll<TE>(DependencyObject root) where TE : DependencyObject
        {
            var list = new List<TE>();
            Walk(root, d => { if (d is TE t) list.Add(t); return true; });
            return list;
        }

        private static void Select(MainViewModel vm, int macro, int step)
        {
            vm.SelectedMacro = vm.Settings.Macros[macro];
            vm.SelectedStep = vm.SelectedMacro.Steps[step];
        }

        /// <summary>그림에 쓸 예시 매크로 넷.</summary>
        internal static AppSettings SampleSettings()
        {
            var s = new AppSettings();

            var a = new Macro { Name = "왼쪽 연속 클릭", Hotkey = new KeyCombo(KeyMods.None, 0x75), IntervalMs = 100 };
            a.Steps.Add(new MacroStep());
            a.State = RunState.Running;
            a.DoneCount = 1234;
            s.Macros.Add(a);

            var b = new Macro { Name = "로그인 자동 입력", Hotkey = new KeyCombo(KeyMods.Ctrl, 0x31), IntervalMs = 300, Repeat = RepeatMode.Count, RepeatCount = 1 };
            b.Steps.Add(new MacroStep { Position = PositionMode.Fixed, X = 812, Y = 430, ReturnCursor = true });
            b.Steps.Add(new MacroStep { Kind = StepKind.Text, Text = "myid@example.com" });
            b.Steps.Add(new MacroStep { Kind = StepKind.Key, Key = new KeyCombo(KeyMods.None, 0x09) });
            b.Steps.Add(new MacroStep { Kind = StepKind.Text, Text = "비밀번호는 여기에" });
            b.Steps.Add(new MacroStep { Kind = StepKind.Key, Key = new KeyCombo(KeyMods.None, 0x0D), DelayMs = 1500 });
            b.LastResult = "다 했습니다 · 1번 반복";
            s.Macros.Add(b);

            var c = new Macro { Name = "스크롤 내리기", Hotkey = new KeyCombo(KeyMods.None, 0x76), IntervalMs = 2000 };
            c.Steps.Add(new MacroStep { Kind = StepKind.Wheel, WheelNotches = -5 });
            c.HotkeyProblem = "F7은(는) 다른 프로그램이 이미 쓰고 있습니다. 다른 키를 고르세요.";
            s.Macros.Add(c);

            var d = new Macro { Name = "게임 스킬 연타 (아주 긴 이름이 들어가면 줄임표로)", Hotkey = new KeyCombo(KeyMods.Alt, 0x51), IntervalMs = 50, Enabled = false };
            d.Steps.Add(new MacroStep { Kind = StepKind.Key, Key = new KeyCombo(KeyMods.None, 0x51), HoldMs = 200 });
            d.Steps.Add(new MacroStep { Kind = StepKind.Move, Position = PositionMode.Fixed, X = 1920, Y = 1080 });
            d.Steps.Add(new MacroStep { Button = ClickButton.Right, Position = PositionMode.StartPoint, ClickCount = 2 });
            s.Macros.Add(d);
            return s;
        }

        internal static BitmapSource Render(FrameworkElement el, double w, double h, double scale)
        {
            el.Measure(new Size(w, h));
            el.Arrange(new Rect(0, 0, w, h));
            el.UpdateLayout();
            Flush();
            el.UpdateLayout();
            var rtb = new RenderTargetBitmap((int)Math.Ceiling(w * scale), (int)Math.Ceiling(h * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            rtb.Render(el);
            rtb.Freeze();
            return rtb;
        }

        private static void Flush()
        {
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));
        }

        private static void Save(BitmapSource bmp, string path)
        {
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using (var f = File.Create(path)) enc.Save(f);
        }

        /// <summary>배치할 자리가 모자라 잘린 요소(LayoutClip)를 찾는다. 스크롤 안쪽과 글 칸 내부는 뺀다.</summary>
        internal static List<string> FindClipping(DependencyObject root)
        {
            var found = new List<string>();
            Walk(root, d =>
            {
                if (!(d is FrameworkElement fe) || fe.ActualWidth <= 0) return true;
                // 맨 위 요소는 시험 창(이 세션 화면 크기에 묶임)이 자르는 것이라 뺀다.
                if (ReferenceEquals(d, root)) return true;
                var clip = LayoutInformation.GetLayoutClip(fe);
                if (clip != null && !clip.IsEmpty())
                {
                    var b = clip.Bounds;
                    bool real = b.Width + 0.5 < fe.ActualWidth || b.Height + 0.5 < fe.ActualHeight;
                    if (real)
                        found.Add($"{Describe(fe)} 실제 {fe.ActualWidth:F0}x{fe.ActualHeight:F0}, 보이는 곳 {b.Width:F0}x{b.Height:F0}");
                }
                return !(fe is TextBox); // 글 칸 안쪽(스크롤되는 글)은 원래 잘라 보인다
            });
            return found;
        }

        /// <summary>줄임표(…)로 줄어든 글. 잘림은 아니지만 뜻이 가려지는지 사람이 본다.</summary>
        internal static List<string> FindTrimmedText(DependencyObject root)
        {
            var found = new List<string>();
            Walk(root, d =>
            {
                if (d is TextBlock tb && tb.TextTrimming != TextTrimming.None && !string.IsNullOrEmpty(tb.Text))
                {
                    // 화면과 같은 글자 측정 방식(Display)으로 잰다. 1~2px 차이는 측정 방식 차이라 넘긴다.
                    var ft = new FormattedText(tb.Text, CultureInfo.CurrentUICulture, tb.FlowDirection,
                        new Typeface(tb.FontFamily, tb.FontStyle, tb.FontWeight, tb.FontStretch), tb.FontSize, Brushes.Black,
                        null, TextOptions.GetTextFormattingMode(tb), 1.0);
                    if (ft.WidthIncludingTrailingWhitespace > tb.ActualWidth + 3)
                        found.Add($"“{tb.Text}” ({ft.WidthIncludingTrailingWhitespace:F0} > {tb.ActualWidth:F0})");
                }
                return true;
            });
            return found;
        }

        /// <summary>
        /// 보이는 요소만 돈다. 창 없이 그린 화면은 IsVisible이 늘 거짓이라 Visibility로 가린다.
        /// </summary>
        private static void Walk(DependencyObject d, Func<DependencyObject, bool> visit)
        {
            if (d is UIElement ui && ui.Visibility != Visibility.Visible) return;
            if (!visit(d)) return;
            int n = VisualTreeHelper.GetChildrenCount(d);
            for (int i = 0; i < n; i++) Walk(VisualTreeHelper.GetChild(d, i), visit);
        }

        private static string Describe(FrameworkElement fe)
        {
            string text = fe is TextBlock tb ? "“" + tb.Text + "”" : fe is ContentControl cc && cc.Content is string s ? "“" + s + "”" : "";
            return fe.GetType().Name + (string.IsNullOrEmpty(fe.Name) ? "" : "#" + fe.Name) + text;
        }
    }
}
