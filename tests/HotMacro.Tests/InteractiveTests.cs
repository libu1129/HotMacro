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
    internal static class InteractiveTests
    {
        private static readonly StringBuilder Log = new StringBuilder();
        private static int _failures;
        private static Window _win;
        private static Button _button;
        private static TextBox _box;
        private static IntPtr _hwnd;
        private static int _clicks, _doubles, _rights, _wheel;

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
        }

        public static int Run(string outDir)
        {
            Directory.CreateDirectory(outDir);
            string resultPath = Path.Combine(outDir, "interactive-result.txt");
            int code = 0;
            try
            {
                Line($"HotMacro 대화형 시험 {DateTime.Now:yyyy-MM-dd HH:mm:ss} · 세션 {Process.GetCurrentProcess().SessionId} · {Environment.OSVersion}");
                string why = WhyNotSafe();
                if (why != null)
                {
                    Line("시작하지 않음: " + why);
                    code = 3;
                    return code;
                }
                SystemTweaks.OptOutOfPowerThrottling();

                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                BuildWindow();
                _win.ContentRendered += (s, e) => new Thread(() => Sequence(outDir)) { IsBackground = true }.Start();
                _win.Show();
                app.Run();
                code = _failures == 0 ? 0 : 1;
                Line($"끝: 실패 {_failures}");
                return code;
            }
            catch (Exception ex)
            {
                Line("시험 자체 오류: " + ex);
                return 4;
            }
            finally
            {
                File.WriteAllText(resultPath, Log.ToString(), new UTF8Encoding(false));
            }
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
            panel.Children.Add(new TextBlock { Text = "HotMacro 대화형 시험 중입니다. 마우스·키보드를 건드리지 마세요(20초쯤).", Margin = new Thickness(10), TextWrapping = TextWrapping.Wrap });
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
        }

        private static T Ui<T>(Func<T> f) => _win.Dispatcher.Invoke(f);
        private static void Ui(Action a) => _win.Dispatcher.Invoke(a);

        private static Point CenterOf(FrameworkElement el) => Ui(() => el.PointToScreen(new Point(el.ActualWidth / 2, el.ActualHeight / 2)));

        private static bool OursAt(Point p)
        {
            IntPtr h = WindowFromPoint(new POINT { X = (int)p.X, Y = (int)p.Y });
            GetWindowThreadProcessId(h, out uint pid);
            return pid == (uint)Process.GetCurrentProcess().Id;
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

                // 10. 실제 앱을 휴대 모드로 띄워 화면 찍기
                CaptureRealApp(outDir);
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
                SetCursorPos(startX, startY);
                Ui(() => Application.Current.Shutdown());
            }
        }

        private static void CaptureRealApp(string outDir)
        {
            if (Process.GetProcessesByName("HotMacro").Any(p => p.SessionId == Process.GetCurrentProcess().SessionId))
            {
                Line("     (이미 HotMacro가 돌고 있어 실제 앱 화면 찍기는 건너뜀)");
                return;
            }
            string src = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "HotMacro.exe");
            string dir = Path.Combine(Path.GetTempPath(), "HotMacroInteractive-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(dir);
            string exe = Path.Combine(dir, "HotMacro.exe");
            File.Copy(src, exe);
            File.WriteAllText(Path.Combine(dir, SettingsStore.PortableFileName), SettingsSerializer.ToJson(UiTests.SampleSettings()), new UTF8Encoding(false));

            var p = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = dir });
            try
            {
                IntPtr h = IntPtr.Zero;
                for (int i = 0; i < 100 && h == IntPtr.Zero; i++) { Thread.Sleep(100); p.Refresh(); h = p.MainWindowHandle; }
                Check("실제 앱 창이 뜸(휴대 모드)", h != IntPtr.Zero, $"창 {(h == IntPtr.Zero ? "없음" : "있음")}");
                if (h == IntPtr.Zero) return;
                Thread.Sleep(1500);
                GetWindowRect(h, out RECT r);
                int w = r.Right - r.Left, hh = r.Bottom - r.Top;
                using (var bmp = new System.Drawing.Bitmap(w, hh))
                {
                    using (var g = System.Drawing.Graphics.FromImage(bmp))
                    {
                        IntPtr dc = g.GetHdc();
                        PrintWindow(h, dc, 2 /*PW_RENDERFULLCONTENT*/);
                        g.ReleaseHdc(dc);
                    }
                    bmp.Save(Path.Combine(outDir, "real-app.png"), System.Drawing.Imaging.ImageFormat.Png);
                }
                Line($"     실제 앱 창 {w}x{hh} 찍음 → real-app.png (DPI {GetDpiForWindow(h)})");
            }
            finally
            {
                if (!p.HasExited)
                {
                    p.CloseMainWindow();
                    if (!p.WaitForExit(5000)) p.Kill();
                }
                string log = Path.Combine(dir, "error.log");
                Check("실제 앱 오류 기록 없음", !File.Exists(log), File.Exists(log) ? File.ReadAllText(log) : "error.log 없음");
                try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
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
    }
}
