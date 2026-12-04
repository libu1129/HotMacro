using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using HotMacro.Engine;
using HotMacro.Model;
using HotMacro.Services;

namespace HotMacro.Tests
{
    /// <summary>
    /// 사용자 화면(대화형 세션)에서만 도는 실제 입력 시험. HotMacro.Tests.exe --interactive [결과 폴더]
    /// 클릭·키는 이 시험이 띄운 맨 위 창에만 보낸다(보내기 전에 그 자리가 시험 창인지 확인).
    /// 잠금 화면·화면 보호기·다른 데스크톱이면 아무것도 보내지 않고 끝낸다.
    /// </summary>
    internal static partial class InteractiveTests
    {
        private static readonly StringBuilder Log = new StringBuilder();
        private static int _failures;
        private static Window _win;
        private static Button _button;
        private static TextBox _box;
        private static IntPtr _hwnd;
        private static int _clicks, _doubles, _rights, _wheel;
        private static Timer _watchdog;
        private const int WatchdogMs = 300_000; // 업데이트 단계(대기 상한 합 약 130초)까지 넉넉히

        /// <summary>자기 창 막기를 끈 실제 입력 장치(시험 창이 같은 프로세스라서).</summary>
        private sealed class TestSink : IInputSink
        {
            private readonly Win32InputSink _inner = new Win32InputSink();
            public readonly List<double> SendTimes = new List<double>();
            private readonly Stopwatch _clock = Stopwatch.StartNew();
            public bool TryGetCursor(out int x, out int y) => _inner.TryGetCursor(out x, out y);
            public void Send(InputBatch batch) { lock (SendTimes) SendTimes.Add(_clock.Elapsed.TotalMilliseconds); _inner.Send(batch); }
            public bool IsOwnWindowAt(int x, int y) => false;
            public bool IsOwnWindowForeground() => false;
            public bool AnyModifierDown() => _inner.AnyModifierDown();
            public bool IsOnScreen(int x, int y) => _inner.IsOnScreen(x, y);
        }

        /// <param name="updateDry">세션 0 미리 돌리기(--update-dry): 업데이트 흐름만, 실제 입력 없이 창 메시지·UI 자동화로 누른다.</param>
        public static int Run(string outDir, bool updateDry = false)
        {
            Directory.CreateDirectory(outDir);
            string resultPath = Path.Combine(outDir, "interactive-result.txt");
            int code = 0;
            try
            {
                Line($"HotMacro 대화형 시험 {DateTime.Now:yyyy-MM-dd HH:mm:ss} · 세션 {Process.GetCurrentProcess().SessionId} · {Environment.OSVersion}");
                _dryInput = updateDry;
                if (updateDry) Line("미리 돌리기: 업데이트 흐름만, 실제 입력 없이(앞 창·단축키 판정은 하지 않음)");
                string why = updateDry ? null : WhyNotSafe();
                if (why != null)
                {
                    Line("시작하지 않음: " + why);
                    code = 3;
                    return code;
                }
                SystemTweaks.OptOutOfPowerThrottling();

                // 예약 작업을 손으로 시작하면 작업의 실행 시간 제한이 듣지 않는다. 시험이 스스로 시간을 잰다.
                _watchdog = new Timer(_ => TimeOut(resultPath), null, WatchdogMs, Timeout.Infinite);
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                BuildWindow();
                _win.ContentRendered += (s, e) => new Thread(() => { if (updateDry) UpdateOnly(outDir); else Sequence(outDir); }) { IsBackground = true }.Start();
                _win.Show();
                app.Run();
                code = _failures == 0 ? 0 : 1;
                Line($"끝: 실패 {_failures} · 미판정 {_undetermined}");
                return code;
            }
            catch (Exception ex)
            {
                Line("시험 자체 오류: " + ex);
                return 4;
            }
            finally
            {
                _watchdog?.Dispose();
                File.WriteAllText(resultPath, Log.ToString(), new UTF8Encoding(false));
            }
        }

        /// <summary>시간 초과: 눌린 수식키를 떼고 결과를 쓴 뒤 프로세스를 끝낸다. 띄운 실제 앱은 작업 개체로 함께 끝난다.</summary>
        private static void TimeOut(string resultPath)
        {
            Check("시간 안에 끝남", false, $"{WatchdogMs / 1000}초를 넘겨 강제로 끝냄");
            foreach (int pid in new[] { _appPid, _app2Pid })
            {
                if (pid == 0) continue;
                try { Process.GetProcessById(pid).Kill(); }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            }
            ReleaseModifiers();
            try { File.WriteAllText(resultPath, Log.ToString(), new UTF8Encoding(false)); } catch (IOException) { }
            Environment.Exit(5);
        }

        // 수식키와, 실제 앱의 누르고 있기 시험이 누르는 W·F11(시험이 중간에 끝나 앱이 누른 채 꺼져도 떼도록)
        private static readonly int[] ModifierVks = { 0x10, 0x11, 0x12, 0x57, 0x7A };

        private static List<int> ModifiersDown() => ModifierVks.Where(vk => (GetAsyncKeyState(vk) & 0x8000) != 0).ToList();

        private static void ReleaseModifiers()
        {
            var down = ModifiersDown();
            if (down.Count == 0) return;
            var b = new InputBatch();
            foreach (int vk in down) b.KeyUp(vk);
            try { new Win32InputSink().Send(b); } catch (InputException) { }
        }

        private static void Line(string s)
        {
            lock (Log) Log.AppendLine(s);
            Console.WriteLine(s);
        }

        private static void Check(string name, bool ok, string detail)
        {
            if (!ok) _failures++;
            Line($"{(ok ? "ok  " : "FAIL")} {name} — {detail}");
        }

        /// <summary>입력을 보내면 안 되는 상태면 까닭.</summary>
        private static string WhyNotSafe()
        {
            int sid = Process.GetCurrentProcess().SessionId;
            if (sid == 0) return "세션 0(화면 없음)";
            if (Process.GetProcessesByName("LogonUI").Any(p => p.SessionId == sid)) return "잠금 화면(LogonUI)";
            bool saver = false;
            if (SystemParametersInfo(0x0072 /*SPI_GETSCREENSAVERRUNNING*/, 0, ref saver, 0) && saver) return "화면 보호기 실행 중";
            IntPtr desk = OpenInputDesktop(0, false, 0x0001 /*DESKTOP_READOBJECTS*/);
            if (desk == IntPtr.Zero) return "입력 데스크톱을 열 수 없음(잠금·UAC 화면일 수 있음)";
            try
            {
                var name = new StringBuilder(256);
                GetUserObjectInformation(desk, 2 /*UOI_NAME*/, name, name.Capacity * 2, out _);
                if (!string.Equals(name.ToString(), "Default", StringComparison.OrdinalIgnoreCase))
                    return "입력 데스크톱이 Default가 아님: " + name;
            }
            finally
            {
                CloseDesktop(desk);
            }
            return null;
        }

        private static void BuildWindow()
        {
            _button = new Button { Content = "시험 버튼", Width = 220, Height = 90, FontSize = 18, Margin = new Thickness(10) };
            _button.Click += (s, e) => _clicks++;
            _button.MouseDoubleClick += (s, e) => _doubles++;
            _button.PreviewMouseRightButtonUp += (s, e) => _rights++;
            _button.PreviewMouseWheel += (s, e) => _wheel += e.Delta;
            _box = new TextBox { Height = 110, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10), FontSize = 14 };
            var panel = new StackPanel();
            panel.Children.Add(new TextBlock { Text = "HotMacro 대화형 시험 중입니다. 마우스·키보드를 건드리지 마세요(2분쯤).", Margin = new Thickness(10), TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(_button);
            panel.Children.Add(_box);
            _win = new Window
            {
                Title = "HotMacro 대화형 시험",
                Width = 560,
                Height = 360,
                Topmost = true,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                Content = panel,
                Background = Brushes.White,
            };
            _win.SourceInitialized += (s, e) => _hwnd = new WindowInteropHelper(_win).Handle;
            RecordInputTimes();
        }

        private static T Ui<T>(Func<T> f) => _win.Dispatcher.Invoke(f);
        private static void Ui(Action a) => _win.Dispatcher.Invoke(a);

        private static Point CenterOf(FrameworkElement el) => Ui(() => el.PointToScreen(new Point(el.ActualWidth / 2, el.ActualHeight / 2)));

        private static bool OursAt(Point p) => OwnerAt(p) != "다른 창";

        /// <summary>그 자리 맨 위 창의 주인: 시험 창 / HotMacro(시험이 띄운 실제 앱의 창·알림) / 다른 창.</summary>
        private static string OwnerAt(Point p)
        {
            IntPtr h = WindowFromPoint(new POINT { X = (int)p.X, Y = (int)p.Y });
            GetWindowThreadProcessId(h, out uint pid);
            if (pid == (uint)Process.GetCurrentProcess().Id) return "시험 창";
            if (_appPid != 0 && pid == (uint)_appPid) return "HotMacro";
            return "다른 창";
        }

        /// <summary>보내기 직전 안전 확인: 클릭 자리가 시험 창이고, 키·글자는 시험 창이 앞에 있어야 한다. 아니면 그만둔다.</summary>
        private sealed class AbortException : Exception
        {
            public AbortException(string m) : base(m) { }
        }

        private static void Guard(Macro m)
        {
            if (WhyNotSafe() is string why) throw new AbortException("화면 상태가 바뀜: " + why);
            foreach (var s in m.Steps)
            {
                if ((s.Kind == StepKind.Click || s.Kind == StepKind.Wheel) && s.Position == PositionMode.Fixed && !OursAt(new Point(s.X, s.Y)))
                    throw new AbortException($"({s.X},{s.Y})에 시험 창이 아닌 창이 있어 그만둠");
                if ((s.Kind == StepKind.Key || s.Kind == StepKind.Text) && GetForegroundWindow() != _hwnd)
                    throw new AbortException("시험 창이 앞에 있지 않아 키·글자를 보내지 않고 그만둠");
            }
        }

        private static MacroRun RunMacro(Macro m, TestSink sink, int timeoutMs = 10000)
        {
            Guard(m);
            var run = new MacroRun(m, sink, false);
            run.Start();
            if (!run.WaitForExit(timeoutMs)) { run.Stop(); run.WaitForExit(2000); }
            Thread.Sleep(250); // 창이 입력을 처리할 틈
            return run;
        }

        private static Macro One(MacroStep s, int count = 1, int interval = 60)
        {
            var m = new Macro { Name = "대화형", Repeat = RepeatMode.Count, RepeatCount = count, IntervalMs = interval };
            m.Steps.Add(s);
            return m;
        }

        private static void Sequence(string outDir)
        {
            var sink = new TestSink();
            sink.TryGetCursor(out int startX, out int startY);
            try
            {
                Thread.Sleep(500);
                Line($"DPI: 창 {GetDpiForWindow(_hwnd)} · 프로세스 인식 {DescribeAwareness()} · 가상 화면 {GetSystemMetrics(76)},{GetSystemMetrics(77)} {GetSystemMetrics(78)}x{GetSystemMetrics(79)}");

                var btn = CenterOf(_button);
                if (!OursAt(btn)) { Check("시험 창이 맨 위", false, "버튼 자리에 다른 창이 있어 그만둠"); return; }

                // 1. 왼쪽 클릭 5번
                var r = RunMacro(One(new MacroStep { Position = PositionMode.Fixed, X = (int)btn.X, Y = (int)btn.Y }, 5, 80), sink);
                Check("왼쪽 클릭 5번", r.EndReason == RunEnd.Completed && Ui(() => _clicks) == 5, $"끝={r.EndReason} {r.ErrorMessage} 클릭 {Ui(() => _clicks)}");

                // 2. 더블클릭: 앞 시험의 80ms 간격 클릭도 윈도우가 더블클릭으로 셀 수 있으므로 이번 단계에서 늘어난 수로 본다.
                int c0 = Ui(() => _clicks), d0 = Ui(() => _doubles);
                Thread.Sleep(600);
                RunMacro(One(new MacroStep { Position = PositionMode.Fixed, X = (int)btn.X, Y = (int)btn.Y, ClickCount = 2 }), sink);
                int dd = Ui(() => _doubles) - d0, dc = Ui(() => _clicks) - c0;
                Check("더블클릭", dd == 1 && dc == 2, $"더블 +{dd} · 클릭 +{dc} (앞 시험에서 이미 더블 {d0})");

                // 3. 오른쪽 클릭
                RunMacro(One(new MacroStep { Position = PositionMode.Fixed, X = (int)btn.X, Y = (int)btn.Y, Button = ClickButton.Right }), sink);
                Check("오른쪽 클릭", Ui(() => _rights) == 1, $"오른쪽 {Ui(() => _rights)}");

                // 4. 휠
                RunMacro(One(new MacroStep { Kind = StepKind.Wheel, WheelNotches = 3, Position = PositionMode.Fixed, X = (int)btn.X, Y = (int)btn.Y }), sink);
                Check("휠 위로 3칸", Ui(() => _wheel) == 360, $"델타 {Ui(() => _wheel)}");

                // 5. 커서 되돌리기
                var away = new Point(btn.X + 140, btn.Y - 60);
                SetCursorPos((int)away.X, (int)away.Y);
                int c1 = Ui(() => _clicks);
                RunMacro(One(new MacroStep { Position = PositionMode.Fixed, X = (int)btn.X, Y = (int)btn.Y, ReturnCursor = true }), sink);
                sink.TryGetCursor(out int rx, out int ry);
                Check("클릭 뒤 커서 되돌리기", Ui(() => _clicks) == c1 + 1 && rx == (int)away.X && ry == (int)away.Y,
                    $"클릭 +{Ui(() => _clicks) - c1} · 커서 ({rx},{ry}) 기대 ({(int)away.X},{(int)away.Y})");

                // 6. 정규화 좌표 정확도(모든 모니터의 모서리·가운데 + 고른 점)
                var points = new List<(int x, int y)>();
                foreach (var s in System.Windows.Forms.Screen.AllScreens)
                {
                    var b = s.Bounds;
                    points.Add((b.Left, b.Top)); points.Add((b.Right - 1, b.Top)); points.Add((b.Left, b.Bottom - 1));
                    points.Add((b.Right - 1, b.Bottom - 1)); points.Add((b.Left + b.Width / 2, b.Top + b.Height / 2));
                    for (int i = 1; i < 10; i++) points.Add((b.Left + b.Width * i / 10 + i, b.Top + b.Height * (10 - i) / 10 - i));
                }
                int worst = 0;
                string worstAt = "";
                foreach (var (x, y) in points)
                {
                    new Win32InputSink().Send(new InputBatch().MoveTo(x, y));
                    Thread.Sleep(15);
                    sink.TryGetCursor(out int gx, out int gy);
                    int d = Math.Max(Math.Abs(gx - x), Math.Abs(gy - y));
                    if (d > worst) { worst = d; worstAt = $"({x},{y})→({gx},{gy})"; }
                }
                Check("정규화 좌표가 같은 픽셀로", worst == 0, $"{points.Count}점 중 최대 오차 {worst}px {worstAt}");

                // 6b. 모니터 안 판정(입력 없음), 6c. 화면에서 고르기(누를 자리마다 시험 창을 깔아 둠)
                MonitorPredicateCheck();
                PickerCheck();
                Ui(() => { _win.Activate(); });
                Thread.Sleep(300);

                // 7. 글자·키(글 칸을 눌러 포커스를 준 뒤)
                var boxPt = CenterOf(_box);
                if (!OursAt(boxPt)) { Check("글 칸이 맨 위", false, "그만둠"); return; }
                RunMacro(One(new MacroStep { Position = PositionMode.Fixed, X = (int)boxPt.X, Y = (int)boxPt.Y }), sink);
                bool fg = GetForegroundWindow() == _hwnd && Ui(() => _box.IsKeyboardFocused);
                Check("시험 창이 앞에 있고 글 칸에 포커스", fg, $"앞 창 {(GetForegroundWindow() == _hwnd ? "시험 창" : "다른 창")}");
                if (fg)
                {
                    RunMacro(One(new MacroStep { Kind = StepKind.Text, Text = "안녕 HotMacro 😀\n둘째 줄" }), sink);
                    string got = Ui(() => _box.Text);
                    Check("글자 입력(한글·이모지·줄바꿈)", got == "안녕 HotMacro 😀\r\n둘째 줄", $"받은 글 “{got.Replace("\r", "\\r").Replace("\n", "\\n")}”");
                    RunMacro(One(new MacroStep { Kind = StepKind.Key, Key = new KeyCombo(KeyMods.Ctrl, 0x41) }), sink);
                    RunMacro(One(new MacroStep { Kind = StepKind.Key, Key = new KeyCombo(KeyMods.None, 0x2E) }), sink);
                    Check("키 조합(Ctrl+A → Delete)", Ui(() => _box.Text) == "", $"남은 글 “{Ui(() => _box.Text)}”");
                }

                // 8. 전역 단축키: 기본 후보 키가 비어 있는지, 주입한 키로도 발동하는지
                HotkeyManager hk = Ui(() => new HotkeyManager());
                try
                {
                    foreach (var k in new[] { new KeyCombo(KeyMods.None, 0x75), new KeyCombo(KeyMods.None, 0x76), new KeyCombo(KeyMods.None, 0x77),
                                              new KeyCombo(KeyMods.None, 0x78), new KeyCombo(KeyMods.None, 0x13), new KeyCombo(KeyMods.Ctrl, 0x31) })
                    {
                        string err = null;
                        bool ok = Ui(() => hk.TryRegister(k, () => { }, out err));
                        Line($"     단축키 {k.Display}: {(ok ? "등록됨" : "실패 — " + err)}");
                        Ui(() => hk.UnregisterAll());
                    }
                    int fired = 0;
                    var test = new KeyCombo(KeyMods.Ctrl | KeyMods.Alt, 0x78); // Ctrl+Alt+F9
                    string e2 = null;
                    bool reg = Ui(() => hk.TryRegister(test, () => fired++, out e2));
                    if (reg)
                    {
                        new Win32InputSink().Send(new InputBatch().KeyDown(0x11).KeyDown(0x12).KeyDown(0x78).KeyUp(0x78).KeyUp(0x12).KeyUp(0x11));
                        Thread.Sleep(400);
                        Check("주입한 키로 단축키 발동(Ctrl+Alt+F9)", Ui(() => fired) == 1, $"발동 {Ui(() => fired)}번");
                        Ui(() => hk.UnregisterAll());
                        int pauseFired = 0;
                        string e3 = null;
                        if (Ui(() => hk.TryRegister(new KeyCombo(KeyMods.None, 0x13), () => pauseFired++, out e3)))
                        {
                            new Win32InputSink().Send(new InputBatch().KeyDown(0x13).KeyUp(0x13));
                            Thread.Sleep(400);
                            Check("Pause 단축키 발동", Ui(() => pauseFired) == 1, $"발동 {Ui(() => pauseFired)}번");
                        }
                        else Check("Pause 단축키 등록", false, e3);
                    }
                    else Check("Ctrl+Alt+F9 등록", false, e2);
                }
                finally
                {
                    Ui(() => hk.Dispose());
                }

                // 9. 간격 정밀도: 창이 보일 때와 최소화했을 때(이동만, 시작 자리 그대로라 화면에 영향 없음)
                foreach (bool minimized in new[] { false, true })
                {
                    Ui(() => _win.WindowState = minimized ? WindowState.Minimized : WindowState.Normal);
                    Thread.Sleep(800);
                    var timing = new TestSink();
                    var m = One(new MacroStep { Kind = StepKind.Move, Position = PositionMode.StartPoint }, 200, 10);
                    RunMacro(m, timing, 8000);
                    var t = timing.SendTimes;
                    var gaps = t.Zip(t.Skip(1), (a, b) => b - a).OrderBy(g => g).ToList();
                    double mean = gaps.Average(), p95 = gaps[(int)(gaps.Count * 0.95)], max = gaps.Last(), total = t.Last() - t.First();
                    Check($"10ms 간격 200번({(minimized ? "창 최소화" : "창 보임")})", Math.Abs(total - 1990) < 60 && p95 < 13,
                        $"전체 {total:F0}ms(기대 1990) · 평균 {mean:F2} · 95% {p95:F2} · 최대 {max:F2}ms");
                }
                Ui(() => _win.WindowState = WindowState.Normal);

                // 10. 실제 앱 전체 흐름: 휴대 모드로 띄운 HotMacro가 단축키로 이 시험 창(다른 프로세스)에 입력을 보내는지
                // 시험 코드 쪽 예외(그림 찍기 등)로 뒤 항목까지 건너뛰지 않게 따로 잡는다. 안전 확인으로 멈춘 것은 그대로 끝낸다.
                try { AppFlow(outDir); }
                catch (AbortException) { throw; }
                catch (Exception ex) { Check("앱 전체 흐름 진행", false, ex.ToString()); }

                // 11. 저장 위치가 모니터 사이 빈 곳일 때 창 보정(보통·최대화), 숫자 칸 닫기 저장
                AppPlacementChecks(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "HotMacro.exe"));

                // 12. 업데이트: 옛 판(1.0.0 표기, 가짜 서버)에서 실제 클릭으로 처음 질문·[업데이트]·확인 → 이 빌드로 바뀌어 다시 뜸
                //     (시험 창을 옮기므로 맨 끝에 둔다)
                try { UpdateFlow(outDir); }
                catch (AbortException) { throw; }
                catch (Exception ex) { Check("업데이트 흐름 진행", false, ex.ToString()); }
            }
            catch (AbortException ex)
            {
                Check("안전 확인", false, ex.Message);
            }
            catch (Exception ex)
            {
                Check("시험 진행", false, ex.ToString());
            }
            finally
            {
                ReleaseModifiers(); // 중간에 끝나 앱이 누른 키가 남았으면 뗀다
                SetCursorPos(startX, startY);
                Ui(() => Application.Current.Shutdown());
            }
        }

        // ---------------- 실제 앱 전체 흐름 ----------------

        private static readonly KeyCombo KeyCount = new KeyCombo(KeyMods.Ctrl | KeyMods.Shift, 0x75);  // Ctrl+Shift+F6
        private static readonly KeyCombo KeyToggle = new KeyCombo(KeyMods.Ctrl | KeyMods.Shift, 0x76); // Ctrl+Shift+F7
        private static readonly KeyCombo KeyText = new KeyCombo(KeyMods.Ctrl | KeyMods.Shift, 0x78);   // Ctrl+Shift+F9
        private static readonly KeyCombo KeyDouble = new KeyCombo(KeyMods.Alt, 0x79);                  // Alt+F10
        private static readonly KeyCombo KeyStopAll = new KeyCombo(KeyMods.None, 0x13);                // Pause
        private const string TypedText = "끝까지 시험 😀";
        private static int _appPid;  // 시험이 띄운 실제 앱
        private static int _app2Pid; // 두 번째 실행

        private static int Clicks() => Ui(() => _clicks);
        private static int Doubles() => Ui(() => _doubles);

        private static bool WaitFor(Func<bool> cond, int timeoutMs)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (cond()) return true;
                Thread.Sleep(50);
            }
            return cond();
        }

        private static void Park(Point p)
        {
            SetCursorPos((int)p.X, (int)p.Y);
            Thread.Sleep(80);
        }

        private static bool ForegroundIsOurs()
        {
            GetWindowThreadProcessId(GetForegroundWindow(), out uint pid);
            return pid == (uint)Process.GetCurrentProcess().Id || (_appPid != 0 && pid == (uint)_appPid);
        }

        /// <summary>단축키를 주입한다. holdModsMs만큼 수식키를 누른 채로 두었다가 뗀다(사람이 누르는 것처럼).</summary>
        private static void Inject(KeyCombo k, Point mustBeOurs, int holdModsMs = 0)
        {
            if (WhyNotSafe() is string why) throw new AbortException("화면 상태가 바뀜: " + why);
            if (!OursAt(mustBeOurs)) throw new AbortException("매크로가 누를 자리에 시험 창이 아닌 창이 있어 그만둠");
            // 수식키 누름·뗌은 앞 창으로 간다. 앞 창이 사용자 창이면 보내지 않는다(전환 중 잠깐 비는 것은 기다림).
            if (!WaitFor(ForegroundIsOurs, 600)) throw new AbortException("앞 창이 시험 창·HotMacro가 아니어서 단축키를 보내지 않고 그만둠");
            var mods = new List<int>();
            if (k.Has(KeyMods.Ctrl)) mods.Add(0x11);
            if (k.Has(KeyMods.Alt)) mods.Add(0x12);
            if (k.Has(KeyMods.Shift)) mods.Add(0x10);
            var down = new InputBatch();
            foreach (int m in mods) down.KeyDown(m);
            down.KeyDown(k.Vk).KeyUp(k.Vk);
            var up = new InputBatch();
            for (int i = mods.Count - 1; i >= 0; i--) up.KeyUp(mods[i]);
            var sink = new Win32InputSink();
            if (holdModsMs <= 0 || up.Count == 0)
            {
                foreach (var a in up.Actions) down.Actions.Add(a);
                sink.Send(down);
            }
            else
            {
                sink.Send(down);
                Thread.Sleep(holdModsMs);
                sink.Send(up);
            }
        }

        private static Macro E2EMacro(string name, KeyCombo key, int count, int intervalMs, params MacroStep[] steps)
        {
            var m = new Macro { Name = name, Hotkey = key, Repeat = RepeatMode.Count, RepeatCount = count, IntervalMs = intervalMs };
            foreach (var st in steps) m.Steps.Add(st);
            return m;
        }

        private static MacroStep ClickAt(Point p, int clicks = 1, bool returnCursor = false)
            => new MacroStep { Kind = StepKind.Click, Position = PositionMode.Fixed, X = (int)p.X, Y = (int)p.Y, ClickCount = clicks, ReturnCursor = returnCursor };

        /// <summary>아무 입력 없이 기다리기만 하는 단계(현재 위치로 이동은 보내는 것이 없다).</summary>
        private static MacroStep WaitStep(int ms) => new MacroStep { Kind = StepKind.Move, Position = PositionMode.Current, DelayMs = ms };

        private static string ForegroundName(MenuProbe probe)
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == _hwnd) return "시험 창";
            if (probe != null && fg == probe.Handle) return "메뉴 확인 창";
            GetWindowThreadProcessId(fg, out uint pid);
            return _appPid != 0 && pid == (uint)_appPid ? "HotMacro 창" : "다른 창";
        }

        private static void AppFlow(string outDir)
        {
            int sid = Process.GetCurrentProcess().SessionId;
            foreach (var old in Process.GetProcessesByName("HotMacro").Where(x => x.SessionId == sid))
            {
                string path = null;
                try { path = old.MainModule?.FileName; } catch (System.ComponentModel.Win32Exception) { } catch (InvalidOperationException) { }
                if (path != null && path.IndexOf(@"\HotMacroInteractive-", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    old.Kill();
                    old.WaitForExit(3000);
                    Line("     (지난 시험에서 남은 시험용 HotMacro를 끝냄)");
                }
                else
                {
                    Check("앱 전체 흐름 시험 수행", false, "사용자의 HotMacro가 돌고 있어 건너뜀");
                    return;
                }
            }
            foreach (string oldDir in Directory.GetDirectories(Path.GetTempPath(), "HotMacroInteractive-*"))
            {
                try { Directory.Delete(oldDir, true); Line("     (지난 시험의 임시 폴더를 지움)"); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            Ui(() => { _win.WindowState = WindowState.Normal; _win.Activate(); });
            Thread.Sleep(400);
            var btn = CenterOf(_button);
            var box = CenterOf(_box);
            if (!OursAt(btn) || !OursAt(box)) throw new AbortException("시험 창 자리가 가려져 앱 시험을 그만둠");
            var parkCover = new Point(btn.X - 40, btn.Y - 30); // 알림(커서 +18,+22)이 단추 가운데를 덮는 자리
            var parkClear = new Point(btn.X + 40, btn.Y + 20); // 알림이 단추·글 칸 가운데를 덮지 않는 자리

            // 휴대 모드 설정: 매크로 넷, 모두 횟수가 정해져 있어 멈춤이 안 돼도 스스로 그친다(가장 긴 것 10초).
            var settings = new AppSettings
            {
                ShowToasts = true,
                StartDelaySec = 0,
                MinimizeToTray = true,
                Topmost = false,
                StopAllHotkey = KeyStopAll,
                UpdateCheck = false, // 처음 실행 질문 상자가 시험을 막지 않게
            };
            settings.WindowLeft = 20;
            settings.WindowTop = 20;
            settings.Macros.Add(E2EMacro("E2E 횟수", KeyCount, 3, 80, WaitStep(300), ClickAt(btn, returnCursor: true)));
            settings.Macros.Add(E2EMacro("E2E 켜고 끄기", KeyToggle, 200, 50, ClickAt(btn, returnCursor: true)));
            settings.Macros.Add(E2EMacro("E2E 글자", KeyText, 1, 300, ClickAt(box), new MacroStep { Kind = StepKind.Text, Text = TypedText }));
            settings.Macros.Add(E2EMacro("E2E 더블클릭", KeyDouble, 1, 100, WaitStep(700), ClickAt(btn, 2)));
            settings.Macros.Add(E2EMacro("E2E W 누르고 있기", KeyHoldW, 1, 100, new MacroStep { Kind = StepKind.Key, Key = new KeyCombo(KeyMods.None, 0x57), HoldMs = 1500 }));
            settings.Macros.Add(E2EMacro("E2E Shift 누르고 있기", KeyHoldShift, 1, 100, new MacroStep { Kind = StepKind.Key, Key = new KeyCombo(KeyMods.Shift, 0x7A), HoldMs = 1500 }));

            string src = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "HotMacro.exe");
            string dir = Path.Combine(Path.GetTempPath(), "HotMacroInteractive-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(dir);
            string exe = Path.Combine(dir, "HotMacro.exe");
            string settingsPath = Path.Combine(dir, SettingsStore.PortableFileName);
            Process p = null, p2 = null;
            MenuProbe probe = null, probeMenu = null;
            using (var job = new KillOnCloseJob())
            {
                try
                {
                    try
                    {
                        GetWindowRect(_hwnd, out RECT wr);
                        probe = new MenuProbe(wr.Right + 12, wr.Top);
                        probeMenu = new MenuProbe(wr.Right + 12, wr.Top + 170, menuBar: true);
                    }
                    catch (InvalidOperationException ex)
                    {
                        Line("     메뉴 확인 창을 띄우지 못해 가림 키 확인은 건너뜀: " + ex.Message);
                        probe = null;
                    }

                    File.Copy(src, exe);
                    File.WriteAllText(settingsPath, SettingsSerializer.ToJson(settings), new UTF8Encoding(false));
                    p = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = dir });
                    _appPid = p.Id;
                    if (!job.Add(p)) Line("     (작업 개체에 넣지 못함: 시험이 비정상으로 끝나면 실제 앱이 남을 수 있음)");

                    IntPtr h = IntPtr.Zero;
                    for (int i = 0; i < 100 && h == IntPtr.Zero; i++) { Thread.Sleep(100); p.Refresh(); h = p.MainWindowHandle; }
                    Check("실제 앱 창이 뜸(휴대 모드)", h != IntPtr.Zero, h == IntPtr.Zero ? "창 없음" : $"DPI {GetDpiForWindow(h)}");
                    if (h == IntPtr.Zero) return;
                    Thread.Sleep(1500);

                    // 실제 앱이 단축키를 걸었는지: 같은 조합을 이쪽에서 걸면 '이미 다른 프로그램이 씀'이어야 한다.
                    // 앱은 창을 보이기 전에(SourceInitialized) 단축키를 걸므로, 창이 보인 뒤 1.5초면 이쪽이 가로챌 틈은 없다.
                    var registered = new HashSet<KeyCombo>();
                    HotkeyManager hk = Ui(() => new HotkeyManager());
                    try
                    {
                        foreach (var k in new[] { KeyCount, KeyToggle, KeyText, KeyDouble, KeyStopAll, KeyHoldW, KeyHoldShift })
                        {
                            string err = null;
                            bool mine = Ui(() => hk.TryRegister(k, () => { }, out err));
                            Ui(() => hk.UnregisterAll());
                            bool byApp = !mine && err != null && err.Contains("다른 프로그램");
                            if (byApp) registered.Add(k);
                            Check($"실제 앱이 단축키 {k.Display}를 걸었음", byApp, mine ? "시험 쪽에서 걸려 버림(앱이 안 걸었음)" : err);
                        }
                    }
                    finally
                    {
                        Ui(() => hk.Dispose());
                    }

                    // A. 단축키로 시작 → 3번 뒤 스스로 멈춤. 커서를 단추 왼쪽 위에 두어 시작 알림이 클릭 자리를 덮게 한다.
                    //    첫 단계가 0.3초 기다리므로 알림이 먼저 뜨고, 클릭은 커서를 되돌려 알림 자리가 그대로다.
                    if (registered.Contains(KeyCount))
                    {
                        Park(parkCover);
                        int c0 = Clicks();
                        Inject(KeyCount, btn);
                        RECT toast = default;
                        bool toastSeen = false;
                        var sw = Stopwatch.StartNew();
                        while (!toastSeen && sw.ElapsedMilliseconds < 1000)
                        {
                            toastSeen = FindToast(_appPid, out toast);
                            if (!toastSeen) Thread.Sleep(30);
                        }
                        long toastMs = sw.ElapsedMilliseconds;
                        string atBtn = toastSeen ? OwnerAt(btn) : "-";
                        WaitFor(() => Clicks() - c0 >= 3, 4000);
                        Thread.Sleep(500);
                        bool covers = toastSeen && toast.Left <= btn.X && btn.X < toast.Right && toast.Top <= btn.Y && btn.Y < toast.Bottom;
                        Check("시작 알림이 커서 옆에 뜸", toastSeen && Math.Abs(toast.Left - ((int)parkCover.X + 18)) <= 2 && Math.Abs(toast.Top - ((int)parkCover.Y + 22)) <= 2,
                            toastSeen ? $"알림 ({toast.Left},{toast.Top})~({toast.Right},{toast.Bottom}) · 커서 ({(int)parkCover.X},{(int)parkCover.Y})" : "1초 안에 못 찾음");
                        Check("단축키로 시작 → 3번 뒤 스스로 멈춤", Clicks() - c0 == 3,
                            $"클릭 +{Clicks() - c0} · 알림이 클릭 자리를 {(covers ? "덮은 채" : "덮지 않은 채")}(주입 뒤 {toastMs}ms에 보임, 첫 클릭은 약 300ms) · 그 자리 맨 위 창 판정: {atBtn}");
                        Line($"     A 뒤 앞 창: {ForegroundName(probe)}");
                    }

                    // D. Alt가 든 단축키: Alt를 뗄 때 앞 창이 메뉴 모드에 들지 않는지(가림 키)와 더블클릭.
                    //    대조로 Alt만 눌렀다 떼어 그 창이 메뉴 모드에 드는지 먼저 본다. 매크로는 0.7초 기다린 뒤 클릭한다.
                    if (registered.Contains(KeyDouble))
                    {
                        Park(parkClear);
                        Thread.Sleep(600);
                        bool? menuCtl = null, menuD = null;
                        if (probe != null && probe.Activate())
                        {
                            if (WhyNotSafe() is string why) throw new AbortException("화면 상태가 바뀜: " + why);
                            if (GetForegroundWindow() != probe.Handle) throw new AbortException("Alt를 보내기 직전 앞 창이 메뉴 확인 창이 아니어서 그만둠");
                            new Win32InputSink().Send(new InputBatch().KeyDown(0x12).KeyUp(0x12));
                            Thread.Sleep(300);
                            menuCtl = probe.InMenuMode();
                            if (menuCtl == true && !probe.CancelMenu()) throw new AbortException("메뉴 확인 창의 메뉴 모드가 풀리지 않아 그만둠");
                            if (!probe.Activate()) { Line("     (대조 뒤 메뉴 확인 창을 다시 앞으로 못 가져와 가림 키 판정은 건너뜀)"); menuCtl = null; }
                        }
                        else if (probe != null) Line("     (메뉴 확인 창을 앞으로 가져오지 못해 가림 키 확인은 건너뜀)");

                        int d0 = Doubles(), c1 = Clicks();
                        if (menuCtl != null && GetForegroundWindow() != probe.Handle)
                        {
                            Line("     (Alt+F10 주입 직전 앞 창이 메뉴 확인 창이 아니어서 가림 키 판정은 건너뜀)");
                            menuCtl = null;
                        }
                        Inject(KeyDouble, btn, 150);
                        Thread.Sleep(300);
                        if (menuCtl != null)
                        {
                            if (GetForegroundWindow() != probe.Handle)
                            {
                                Line("     (Alt를 뗀 뒤 앞 창이 메뉴 확인 창이 아니어서 가림 키 판정은 건너뜀)");
                                menuCtl = null;
                            }
                            else
                            {
                                menuD = probe.InMenuMode();
                                if (menuD == true && !probe.CancelMenu()) throw new AbortException("메뉴 확인 창의 메뉴 모드가 풀리지 않아 그만둠");
                            }
                        }
                        WaitFor(() => Clicks() - c1 >= 2, 3000);
                        Thread.Sleep(400);
                        Check("Alt+F10으로 더블클릭", Doubles() - d0 == 1 && Clicks() - c1 == 2, $"더블 +{Doubles() - d0} · 클릭 +{Clicks() - c1}");
                        if (menuCtl == true)
                            Check("Alt 단축키를 떼도 앞 창이 메뉴 모드에 안 듦(가림 키)", menuD == false,
                                menuD == true ? "메뉴 모드에 듦" : "메뉴 모드 아님 · 대조(Alt만 누름)는 메뉴 모드에 듦");
                        else if (menuCtl == false)
                            Line("     가림 키: 대조(Alt만 누름)에서도 메뉴 모드가 안 생겨 판정하지 못함");

                        // D2. 메뉴 막대가 있는 창, 가림 키 없는 대조 포함
                        if (probeMenu != null) MenuBarAltCheck(probeMenu, btn, parkClear);
                    }

                    // B. 단축키로 켜고 다시 눌러 멈춤(도는 동안 커서 옆 알림·앱 창을 찍는다). 200번(10초) 전에 멈춰야 한다.
                    bool quiet = true; // 켜고 끄기 매크로가 멈췄는지(안 멈췄으면 글자 시험을 건너뜀)
                    if (registered.Contains(KeyToggle))
                    {
                        Park(parkClear);
                        Thread.Sleep(600);
                        int b0 = Clicks();
                        Inject(KeyToggle, btn);
                        Thread.Sleep(500);
                        CaptureScreenAroundCursor(Path.Combine(outDir, "app-toast.png"));
                        CaptureWindow(h, Path.Combine(outDir, "app-running.png"));
                        Inject(KeyToggle, btn);
                        Thread.Sleep(300);
                        int b1 = Clicks();
                        Thread.Sleep(500);
                        int b2 = Clicks();
                        quiet = b2 == b1;
                        Check("단축키로 켜고 다시 눌러 멈춤", b1 - b0 >= 6 && b1 - b0 < 200 && b2 == b1,
                            $"켠 동안 +{b1 - b0}(50ms 간격, 200번 전에 멈춰야 함) · 멈춘 뒤 +{b2 - b1}");

                        // 모두 멈춤
                        if (registered.Contains(KeyStopAll) && quiet)
                        {
                            Thread.Sleep(400);
                            int e0 = Clicks();
                            Inject(KeyToggle, btn);
                            Thread.Sleep(400);
                            Inject(KeyStopAll, btn);
                            Thread.Sleep(300);
                            int e1 = Clicks();
                            Thread.Sleep(500);
                            int e2 = Clicks();
                            quiet = e2 == e1;
                            Check("모두 멈춤(Pause)으로 멈춤", e1 - e0 >= 4 && e1 - e0 < 200 && e2 == e1, $"켠 동안 +{e1 - e0} · 멈춘 뒤 +{e2 - e1}");
                        }
                    }

                    // E. 보통 키 누르고 있기 동안 다른 매크로가 도는지, Shift 누르고 있기 동안은 기다리는지
                    if (quiet && registered.Contains(KeyToggle) && registered.Contains(KeyHoldW) && registered.Contains(KeyHoldShift))
                        quiet = KeyHoldConcurrencyCheck(btn, parkClear);

                    // 글자: 실제 앱이 이 시험 창(다른 프로세스)의 글 칸을 누르고 한글·이모지를 넣는다
                    if (registered.Contains(KeyText) && !quiet)
                        Line("     (켜고 끄기 매크로가 아직 돌고 있어 글자 시험은 건너뜀)");
                    else if (registered.Contains(KeyText))
                    {
                        Park(parkClear);
                        Thread.Sleep(400);
                        Ui(() => _box.Clear());
                        Inject(KeyText, box);
                        WaitFor(() => Ui(() => _box.Text).Length >= TypedText.Length, 4000);
                        Thread.Sleep(300);
                        string got = Ui(() => _box.Text);
                        Check("실제 앱이 다른 프로그램 창에 한글·이모지 입력", got == TypedText, $"받은 글 “{got}”");
                    }

                    // 두 번째 실행은 첫 실행을 깨우고 바로 끝난다
                    Line($"     두 번째 실행 전 앞 창: {ForegroundName(probe)}");
                    p2 = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = dir });
                    _app2Pid = p2.Id;
                    job.Add(p2);
                    bool exited2 = p2.WaitForExit(5000);
                    Check("두 번째 실행은 바로 끝남(한 번만 실행)", exited2 && p2.ExitCode == 0, exited2 ? $"끝남 코드 {p2.ExitCode}" : "5초 안에 안 끝남");
                    if (!exited2) { p2.Kill(); p2.WaitForExit(3000); }
                    bool cameForward = WaitFor(() => ForegroundName(probe) == "HotMacro 창", 1500);
                    Check("두 번째 실행 때 기존 창이 앞 창이 됨", cameForward, $"앞 창: {ForegroundName(probe)}");

                    // 창 닫기로 끝나고, 끝낼 때 설정을 저장한다
                    DateTime beforeClose = File.GetLastWriteTimeUtc(settingsPath);
                    p.CloseMainWindow();
                    bool closed = p.WaitForExit(6000);
                    Check("창 닫기로 끝남", closed, closed ? $"끝남 코드 {p.ExitCode}" : "6초 안에 안 끝남");
                    DateTime afterClose = File.GetLastWriteTimeUtc(settingsPath);
                    var saved = SettingsSerializer.FromJson(File.ReadAllText(settingsPath, Encoding.UTF8));
                    Check("끝낼 때 설정 저장", closed && afterClose > beforeClose && saved.Macros.Count == 6 && saved.Macros[1].Name == "E2E 켜고 끄기" && File.Exists(settingsPath + ".bak"),
                        $"닫은 뒤 파일 {(afterClose > beforeClose ? "새로 씀" : "그대로")} · 매크로 {saved.Macros.Count}개 · .bak {(File.Exists(settingsPath + ".bak") ? "있음" : "없음")}");
                }
                finally
                {
                    // 정상 경로라면 앱은 이미 창 닫기로 끝났다. 여기서 살아 있으면 중단·예외 경로이므로
                    // 도는 매크로가 더 누르지 않게 곧바로 끝낸다(이 시험의 클릭·키는 한 번에 보내 눌린 채 남지 않는다).
                    foreach (var proc in new[] { p, p2 })
                    {
                        if (proc == null) continue;
                        try { if (!proc.HasExited) { proc.Kill(); proc.WaitForExit(3000); } }
                        catch (InvalidOperationException) { }
                        catch (System.ComponentModel.Win32Exception) { }
                    }
                    var heldAtKill = ModifiersDown(); // 판정용으로 먼저 본 뒤
                    ReleaseModifiers();               // 아래 정리가 터져도 키가 눌린 채 남지 않게 곧바로 뗀다
                    probe?.Dispose();
                    probeMenu?.Dispose();
                    string log = Path.Combine(dir, "error.log");
                    Check("실제 앱 오류 기록 없음", !File.Exists(log), File.Exists(log) ? File.ReadAllText(log) : "error.log 없음");
                    var left = Process.GetProcessesByName("HotMacro").Select(x => x.Id).Where(id => id == _appPid || (_app2Pid != 0 && id == _app2Pid)).ToList();
                    Check("시험용 HotMacro가 남지 않음", left.Count == 0, left.Count == 0 ? "남은 프로세스 없음" : "남음: " + string.Join(",", left));
                    var held = heldAtKill;
                    Check("끝나고 눌린 키 없음", held.Count == 0, held.Count == 0 ? "Ctrl·Alt·Shift·W·F11 모두 떼어짐" : "눌린 키: " + string.Join(",", held.Select(v => "0x" + v.ToString("X2"))));
                    ReleaseModifiers();
                    _appPid = 0;
                    _app2Pid = 0;
                    try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                }
            }
        }

        /// <summary>실제 앱의 커서 옆 알림(겹친·클릭이 지나가는 창)을 찾는다.</summary>
        private static bool FindToast(int pid, out RECT rect)
        {
            RECT found = default;
            bool ok = false;
            EnumWindows((h, _) =>
            {
                GetWindowThreadProcessId(h, out uint wp);
                if (wp != (uint)pid || !IsWindowVisible(h)) return true;
                int ex = GetWindowLong(h, -20 /*GWL_EXSTYLE*/);
                if ((ex & 0x80020) != 0x80020) return true; // WS_EX_LAYERED | WS_EX_TRANSPARENT
                GetWindowRect(h, out found);
                ok = true;
                return false;
            }, IntPtr.Zero);
            rect = found;
            return ok;
        }

        /// <summary>
        /// Alt 메뉴 가림 키 확인용 보통 윈도우 창(WinForms, 자기 스레드). Alt를 눌렀다 떼면 이런 창은 메뉴 모드에 든다.
        /// </summary>
        private sealed class MenuProbe : IDisposable
        {
            private readonly Thread _thread;
            private readonly ManualResetEventSlim _ready = new ManualResetEventSlim();
            private System.Windows.Forms.Form _form;
            private uint _threadId;

            public MenuProbe(int x, int y, bool menuBar = false)
            {
                _thread = new Thread(() =>
                {
                    _threadId = GetCurrentThreadId();
                    _form = new System.Windows.Forms.Form
                    {
                        Text = menuBar ? "HotMacro 시험 — 메뉴 막대" : "HotMacro 시험 — 메뉴 확인",
                        StartPosition = System.Windows.Forms.FormStartPosition.Manual,
                        Location = new System.Drawing.Point(x, y),
                        Size = new System.Drawing.Size(320, 150),
                        TopMost = true,
                        ShowInTaskbar = false,
                    };
                    if (menuBar)
                        _form.Menu = new System.Windows.Forms.MainMenu(new[] { new System.Windows.Forms.MenuItem("파일(&F)"), new System.Windows.Forms.MenuItem("편집(&E)") });
                    _form.Controls.Add(new System.Windows.Forms.Label
                    {
                        Text = "Alt 키 시험용 창입니다.",
                        Dock = System.Windows.Forms.DockStyle.Fill,
                        TextAlign = System.Drawing.ContentAlignment.MiddleCenter,
                    });
                    _form.Shown += (s, e) => { Handle = _form.Handle; _ready.Set(); };
                    System.Windows.Forms.Application.Run(_form);
                })
                { IsBackground = true, Name = "메뉴 확인 창" };
                _thread.SetApartmentState(ApartmentState.STA);
                _thread.Start();
                if (!_ready.Wait(5000)) throw new InvalidOperationException("5초 안에 뜨지 않음");
            }

            public IntPtr Handle { get; private set; }

            public bool Activate()
            {
                _form.Invoke(new Action(() => _form.Activate()));
                Thread.Sleep(200);
                return GetForegroundWindow() == Handle;
            }

            public bool InMenuMode()
            {
                var gi = new GUITHREADINFO { cbSize = Marshal.SizeOf(typeof(GUITHREADINFO)) };
                return GetGUIThreadInfo(_threadId, ref gi) && (gi.flags & 0x4 /*GUI_INMENUMODE*/) != 0;
            }

            /// <summary>메뉴 모드를 푼다(WM_CANCELMODE). 풀렸으면 true.</summary>
            public bool CancelMenu()
            {
                SendMessageTimeout(Handle, 0x001F /*WM_CANCELMODE*/, IntPtr.Zero, IntPtr.Zero, 0x2 /*SMTO_ABORTIFHUNG*/, 1000, out _);
                Thread.Sleep(150);
                return !InMenuMode();
            }

            public void Dispose()
            {
                try
                {
                    if (_form != null && !_form.IsDisposed) _form.BeginInvoke(new Action(() => _form.Close()));
                }
                catch (InvalidOperationException) { }
                _thread.Join(3000);
            }
        }

        /// <summary>진단용 그림. 실패해도 시험을 멈추지 않는다.</summary>
        private static void CaptureWindow(IntPtr h, string path)
        {
            try
            {
                GetWindowRect(h, out RECT r);
                int w = r.Right - r.Left, hh = r.Bottom - r.Top;
                if (w <= 0 || hh <= 0) return;
                using (var bmp = new System.Drawing.Bitmap(w, hh))
                {
                    using (var g = System.Drawing.Graphics.FromImage(bmp))
                    {
                        IntPtr dc = g.GetHdc();
                        PrintWindow(h, dc, 2 /*PW_RENDERFULLCONTENT*/);
                        g.ReleaseHdc(dc);
                    }
                    bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                }
                Line($"     실제 앱 창 {w}x{hh} 찍음 → {Path.GetFileName(path)}");
            }
            catch (Exception ex)
            {
                Line("     (앱 창 그림 실패: " + ex.Message + ")");
            }
        }

        /// <summary>
        /// 진단용 그림(겹친 창인 알림도 찍히게 CAPTUREBLT). .NET 4.8의 CopyFromScreen은 SourceCopy|CaptureBlt 조합을
        /// 열거형 검사에서 거절해(실제 화면 시험에서 확인) BitBlt을 직접 부른다. 실패해도 시험을 멈추지 않는다.
        /// </summary>
        private static void CaptureScreenAroundCursor(string path)
        {
            try
            {
                new Win32InputSink().TryGetCursor(out int x, out int y);
                const int w = 560, hh = 200;
                bool blitted;
                // 알파 채널이 있는 비트맵에 GDI로 그리면 알파가 0으로 남아 투명한 그림이 될 수 있어 24비트로 만든다.
                using (var bmp = new System.Drawing.Bitmap(w, hh, System.Drawing.Imaging.PixelFormat.Format24bppRgb))
                {
                    using (var g = System.Drawing.Graphics.FromImage(bmp))
                    {
                        IntPtr dst = g.GetHdc();
                        IntPtr src = GetDC(IntPtr.Zero);
                        try { blitted = BitBlt(dst, 0, 0, w, hh, src, x - 60, y - 60, 0x00CC0020 /*SRCCOPY*/ | 0x40000000 /*CAPTUREBLT*/); }
                        finally
                        {
                            ReleaseDC(IntPtr.Zero, src);
                            g.ReleaseHdc(dst);
                        }
                    }
                    if (blitted) bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                }
                Line(blitted ? $"     커서 둘레 화면 찍음 → {Path.GetFileName(path)}" : "     (커서 둘레 그림 실패: BitBlt 거절)");
            }
            catch (Exception ex)
            {
                Line("     (커서 둘레 그림 실패: " + ex.Message + ")");
            }
        }

        [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, uint rop);
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr h, IntPtr dc);

        /// <summary>이 시험 프로세스가 끝나면(강제 종료 포함) 넣어 둔 프로세스도 함께 끝나게 하는 작업 개체.</summary>
        private sealed class KillOnCloseJob : IDisposable
        {
            private IntPtr _job;

            public KillOnCloseJob()
            {
                _job = CreateJobObject(IntPtr.Zero, null);
                var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
                info.BasicLimitInformation.LimitFlags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                if (_job == IntPtr.Zero || !SetInformationJobObject(_job, 9, ref info, Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION))))
                    throw new InvalidOperationException("작업 개체를 만들지 못함(오류 " + Marshal.GetLastWin32Error() + ")");
            }

            /// <summary>넣었거나 이미 끝난 프로세스면 true.</summary>
            public bool Add(Process p)
            {
                if (AssignProcessToJobObject(_job, p.Handle)) return true;
                return p.HasExited;
            }

            public void Dispose()
            {
                if (_job != IntPtr.Zero) CloseHandle(_job); // 이때 아직 남은 프로세스는 끝난다
                _job = IntPtr.Zero;
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
            {
                public long PerProcessUserTimeLimit;
                public long PerJobUserTimeLimit;
                public uint LimitFlags;
                public UIntPtr MinimumWorkingSetSize;
                public UIntPtr MaximumWorkingSetSize;
                public uint ActiveProcessLimit;
                public UIntPtr Affinity;
                public uint PriorityClass;
                public uint SchedulingClass;
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct IO_COUNTERS
            {
                public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount;
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
            {
                public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
                public IO_COUNTERS IoInfo;
                public UIntPtr ProcessMemoryLimit;
                public UIntPtr JobMemoryLimit;
                public UIntPtr PeakProcessMemoryUsed;
                public UIntPtr PeakJobMemoryUsed;
            }

            [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern IntPtr CreateJobObject(IntPtr attrs, string name);
            [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION info, int len);
            [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
            [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
        }

        private static string DescribeAwareness()
        {
            try
            {
                IntPtr ctx = GetThreadDpiAwarenessContext();
                if (AreDpiAwarenessContextsEqual(ctx, new IntPtr(-4))) return "PerMonitorV2";
                if (AreDpiAwarenessContextsEqual(ctx, new IntPtr(-3))) return "PerMonitor";
                if (AreDpiAwarenessContextsEqual(ctx, new IntPtr(-2))) return "SystemAware";
                return "Unaware";
            }
            catch (EntryPointNotFoundException) { return "알 수 없음"; }
        }

        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT p);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int i);
        [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr h);
        [DllImport("user32.dll")] private static extern IntPtr GetThreadDpiAwarenessContext();
        [DllImport("user32.dll")] private static extern bool AreDpiAwarenessContextsEqual(IntPtr a, IntPtr b);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
        [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetUserObjectInformation(IntPtr h, int index, StringBuilder info, int len, out int needed);
        [DllImport("user32.dll")] private static extern bool SystemParametersInfo(uint action, uint param, ref bool value, uint winIni);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int index);
        private delegate bool EnumWindowsProc(IntPtr h, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint threadId, ref GUITHREADINFO info);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessageTimeout(IntPtr h, int msg, IntPtr wParam, IntPtr lParam, int flags, int timeoutMs, out IntPtr result);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();

        [StructLayout(LayoutKind.Sequential)]
        private struct GUITHREADINFO
        {
            public int cbSize;
            public uint flags;
            public IntPtr hwndActive, hwndFocus, hwndCapture, hwndMenuOwner, hwndMoveSize, hwndCaret;
            public RECT rcCaret;
        }
    }
}
