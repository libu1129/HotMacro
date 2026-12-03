using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using HotMacro.Engine;
using HotMacro.Model;
using HotMacro.Services;

namespace HotMacro.Tests
{
    /// <summary>
    /// 1.0.1에서 더한 동작의 사용자 화면 시험. 입력은 시험 창·시험이 띄운 앱 창에만 보내고,
    /// 화면에서 고르기는 누를 자리마다 시험 창을 깔아 고르기 창이 못 덮어도 사용자 창이 눌리지 않게 한다.
    /// </summary>
    internal static partial class InteractiveTests
    {
        /// <summary>모니터 사이 빈 곳(모니터들을 감싼 사각형 안이지만 어느 모니터에도 없는 점). 없으면 null.</summary>
        private static System.Drawing.Point? _gapPoint;

        private static readonly Stopwatch Clock = Stopwatch.StartNew();
        private static readonly List<double> _clickTimes = new List<double>();                     // UI 스레드에서만 고침
        private static readonly List<(double t, Key key, bool down)> _keyEvents = new List<(double, Key, bool)>(); // UI 스레드에서만 고침

        private static readonly KeyCombo KeyHoldW = new KeyCombo(KeyMods.Ctrl | KeyMods.Shift, 0x77);     // Ctrl+Shift+F8
        private static readonly KeyCombo KeyHoldShift = new KeyCombo(KeyMods.Ctrl | KeyMods.Shift, 0x7A); // Ctrl+Shift+F11

        private static string Show(bool? b) => b == null ? "모름" : b.Value ? "열림" : "안 열림";

        /// <summary>판정하지 못한 항목(통과로 세지 않는다). 끝 줄에 따로 센다.</summary>
        private static int _undetermined;

        private static void Undetermined(string what)
        {
            Interlocked.Increment(ref _undetermined);
            Line("미판정 " + what);
        }

        /// <summary>시험 창이 받은 클릭·키를 시각과 함께 적는다(BuildWindow 뒤에 부른다).</summary>
        private static void RecordInputTimes()
        {
            _button.Click += (s, e) => _clickTimes.Add(Clock.Elapsed.TotalMilliseconds);
            _win.PreviewKeyDown += (s, e) => _keyEvents.Add((Clock.Elapsed.TotalMilliseconds, RealKey(e), true));
            _win.PreviewKeyUp += (s, e) => _keyEvents.Add((Clock.Elapsed.TotalMilliseconds, RealKey(e), false));
        }

        /// <summary>Alt가 든 키는 SystemKey로, 한글 입력기가 잡은 키는 ImeProcessedKey로 온다.</summary>
        private static Key RealKey(KeyEventArgs e)
        {
            if (e.Key == Key.System) return e.SystemKey;
            if (e.Key == Key.ImeProcessed) return e.ImeProcessedKey;
            return e.Key;
        }

        // ---------------- 모니터 안 판정 ----------------

        /// <summary>'어느 모니터 안인가'를 실제 배치로: 모니터 모서리는 참, 모니터 사이 빈 곳과 가상 화면 밖은 거짓. 입력은 보내지 않는다.</summary>
        private static void MonitorPredicateCheck()
        {
            var screens = System.Windows.Forms.Screen.AllScreens.Select(s => s.Bounds).ToList();
            int vx = GetSystemMetrics(76), vy = GetSystemMetrics(77), vw = GetSystemMetrics(78), vh = GetSystemMetrics(79);
            var wrongCorners = new List<string>();
            foreach (var b in screens)
                foreach (var (x, y) in new[] { (b.Left, b.Top), (b.Right - 1, b.Top), (b.Left, b.Bottom - 1), (b.Right - 1, b.Bottom - 1) })
                    if (!Win32InputSink.OnAnyMonitor(x, y)) wrongCorners.Add($"({x},{y})");
            int gapCount = 0, gapWrong = 0;
            for (int gy = vy + 3; gy < vy + vh; gy += Math.Max(1, vh / 40))
                for (int gx = vx + 3; gx < vx + vw; gx += Math.Max(1, vw / 80))
                {
                    if (screens.Any(b => b.Contains(gx, gy))) continue;
                    gapCount++;
                    if (Win32InputSink.OnAnyMonitor(gx, gy)) gapWrong++;
                }
            bool outside = !Win32InputSink.OnAnyMonitor(vx - 5, vy - 5) && !Win32InputSink.OnAnyMonitor(vx + vw + 5, vy + vh + 5);
            _gapPoint = FindGapForWindow(screens, vx, vy, vw, vh);
            if (gapCount == 0) Undetermined("모니터 사이 빈 곳이 없는 배치라 빈 곳 판정은 보지 못함");
            Check("모니터 안 판정(실제 배치: 모서리 참, 빈 곳·바깥 거짓)", wrongCorners.Count == 0 && gapWrong == 0 && outside,
                $"모니터 {screens.Count}개 {string.Join(" ", screens.Select(b => $"[{b.Left},{b.Top} {b.Width}x{b.Height}]"))}" +
                $" · 모서리 틀림 {wrongCorners.Count}{(wrongCorners.Count > 0 ? " " + string.Join(" ", wrongCorners) : "")}" +
                $" · 빈 곳 {gapCount}점 중 참 {gapWrong} · 바깥 {(outside ? "거짓" : "참")}" +
                $" · 창 시험용 빈 곳 {(_gapPoint.HasValue ? $"({_gapPoint.Value.X},{_gapPoint.Value.Y})" : "없음")}");
        }

        /// <summary>
        /// 앱 창 제목 줄의 두 판정점(왼쪽 +80, 가운데 = 왼쪽 +80 +370, 창 폭 900)이 모두 빈 곳이고,
        /// 옛 판정(가상 화면 사각형 안)은 통과하는 자리. 그래야 빈 곳 보정 경로를 실제로 탄다.
        /// </summary>
        private static System.Drawing.Point? FindGapForWindow(List<System.Drawing.Rectangle> screens, int vx, int vy, int vw, int vh)
        {
            bool On(int x, int y) => screens.Any(b => b.Contains(x, y));
            for (int gy = vy + vh - 31; gy > vy + 10; gy -= 10)
                for (int gx = vx + 1; gx + 370 < vx + vw; gx += 10)
                    if (!On(gx, gy) && !On(gx + 370, gy)) return new System.Drawing.Point(gx, gy);
            return null;
        }

        // ---------------- 화면에서 고르기 ----------------

        /// <summary>모니터마다 작업 영역 가운데와 왼쪽 위 안쪽을 눌러, 고른 좌표가 그 픽셀인지(음수 원점·높이 다른 모니터 포함).</summary>
        private static void PickerCheck()
        {
            // 고르기 창이 그 자리를 못 덮어도 클릭이 사용자 창에 가지 않게, 누를 자리마다 깔아 두는 시험 창
            Window guard = Ui(() =>
            {
                var g = new Window
                {
                    Width = 120, Height = 120, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                    Topmost = true, ShowInTaskbar = false, ShowActivated = false, Background = Brushes.LightYellow,
                    WindowStartupLocation = WindowStartupLocation.Manual, Left = -30000, Top = -30000,
                };
                g.Show();
                return g;
            });
            IntPtr guardHwnd = Ui(() => new WindowInteropHelper(guard).Handle);
            uint me = (uint)Process.GetCurrentProcess().Id;
            try
            {
                int ok = 0, total = 0;
                bool stopAll = false;
                var notes = new List<string>();
                foreach (var s in System.Windows.Forms.Screen.AllScreens)
                {
                    if (stopAll) break;
                    var wa = s.WorkingArea;
                    foreach (var (tx, ty) in new[] { (wa.Left + wa.Width / 2, wa.Top + wa.Height / 2), (wa.Left + 40, wa.Top + 40) })
                    {
                        SetWindowPos(guardHwnd, new IntPtr(-1) /*HWND_TOPMOST*/, tx - 60, ty - 60, 120, 120, 0x0010 | 0x0040 /*NOACTIVATE|SHOWWINDOW*/);
                        Thread.Sleep(150);
                        if (OwnerAt(new Point(tx, ty)) != "시험 창") { notes.Add($"({tx},{ty}) 다른 창이 위라 건너뜀"); continue; }
                        if (WhyNotSafe() is string why) throw new AbortException("화면 상태가 바뀜: " + why);
                        total++;
                        var done = new ManualResetEventSlim();
                        bool picked = false;
                        int px = 0, py = 0;
                        _win.Dispatcher.BeginInvoke(new Action(() =>
                        {
                            try { picked = PointPicker.TryPick(out px, out py); }
                            finally { done.Set(); }
                        }));
                        // 고르기 창(이 프로세스의 시험 창·안전 창이 아닌 창)이 그 자리 맨 위가 될 때까지
                        bool covered = WaitFor(() =>
                        {
                            IntPtr root = GetAncestor(WindowFromPoint(new POINT { X = tx, Y = ty }), 2 /*GA_ROOT*/);
                            GetWindowThreadProcessId(root, out uint pid);
                            return pid == me && root != guardHwnd && root != _hwnd;
                        }, 2000);
                        if (!covered)
                        {
                            notes.Add($"({tx},{ty}) 고르기 창이 덮지 않음");
                            Ui(() =>
                            {
                                foreach (var f in System.Windows.Forms.Application.OpenForms.OfType<PointPicker>().ToList())
                                    f.DialogResult = System.Windows.Forms.DialogResult.Cancel;
                            });
                            done.Wait(2000);
                            continue;
                        }
                        new Win32InputSink().Send(new InputBatch().MoveTo(tx, ty).ButtonDown(ClickButton.Left).ButtonUp(ClickButton.Left));
                        bool finished = done.Wait(3000);
                        if (finished && picked && px == tx && py == ty) ok++;
                        else notes.Add($"({tx},{ty})→{(!finished ? "안 닫힘" : picked ? $"({px},{py})" : "안 고름")}");
                        if (!finished)
                        {
                            // 열린 채 남으면 뒤 시험의 클릭을 가로챈다: 닫고 고르기 시험은 그만둔다.
                            Ui(() =>
                            {
                                foreach (var f in System.Windows.Forms.Application.OpenForms.OfType<PointPicker>().ToList())
                                    f.DialogResult = System.Windows.Forms.DialogResult.Cancel;
                            });
                            done.Wait(2000);
                            stopAll = true;
                            break;
                        }
                        Thread.Sleep(150);
                    }
                }
                Check("화면에서 고르기 좌표(모니터마다 가운데·왼쪽 위)", ok == total && total > 0, $"{total}점 중 {ok}점 맞음{(notes.Count > 0 ? " · " + string.Join(" · ", notes) : "")}");
            }
            finally
            {
                Ui(() => guard.Close());
            }
        }

        // ---------------- 보통 키 누르고 있기 동안 다른 매크로 ----------------

        /// <summary>
        /// 켜고 끄기 매크로(50ms 간격 클릭)를 돌리는 동안 다른 매크로가 W를 1.5초 누르고 있으면 클릭이 계속 들어가고,
        /// Shift+F11을 1.5초 누르고 있으면 클릭이 기다리는지(Shift+클릭이 되지 않게).
        /// </summary>
        /// <returns>시험 뒤 켜고 끄기 매크로가 멈췄으면 true.</returns>
        private static bool KeyHoldConcurrencyCheck(Point btn, Point parkClear)
        {
            Park(parkClear);
            Thread.Sleep(400);
            Ui(() => { _keyEvents.Clear(); _clickTimes.Clear(); });
            bool wDone, sDone, stopped;
            // 앱이 몇 초 동안 고정 좌표를 누르므로: 그 자리 맨 위나 앞 창이 남의 창이 되면 곧바로 앱을 끝낸다.
            using (var watch = new SpotWatch(btn))
            {
                Inject(KeyToggle, btn); // 50ms마다 클릭
                Thread.Sleep(400);
                if (!WaitFor(() => GetForegroundWindow() == _hwnd, 1000)) Line("     (W를 누르게 하기 전 앞 창이 시험 창이 아님: " + ForegroundName(null) + ")");
                Inject(KeyHoldW, btn);
                wDone = WaitFor(() => Ui(() => _keyEvents.Any(k => k.key == Key.W && !k.down)), 5000);
                Thread.Sleep(300);
                Inject(KeyHoldShift, btn);
                sDone = WaitFor(() => Ui(() => ShiftHold(_keyEvents.ToList()) != null), 5000);
                Thread.Sleep(600);
                Inject(KeyToggle, btn); // 멈춤
                Thread.Sleep(400);
                int q0 = Clicks();
                Thread.Sleep(400);
                stopped = Clicks() == q0;
                if (watch.Tripped != null) throw new AbortException("누르고 있기 시험 중 안전 감시가 앱을 끝냄: " + watch.Tripped);
            }

            var keys = Ui(() => _keyEvents.ToList());
            var clicks = Ui(() => _clickTimes.ToList());
            var wDown = keys.FirstOrDefault(k => k.key == Key.W && k.down);
            var wUp = keys.FirstOrDefault(k => k.key == Key.W && !k.down);
            bool wSeen = wDone && wDown.down && wUp.t > wDown.t;
            int duringW = wSeen ? clicks.Count(t => t > wDown.t + 60 && t < wUp.t - 60) : -1;
            Check("보통 키(W)를 누르고 있는 동안 다른 매크로 클릭이 계속 들어감", wSeen && duringW >= 10,
                wSeen ? $"W {wUp.t - wDown.t:F0}ms 동안 클릭 {duringW}번(50ms 간격 매크로)" : "W 누름·뗌을 못 봄");
            var sh = ShiftHold(keys);
            int duringS = sh != null ? clicks.Count(t => t > sh.Value.down + 60 && t < sh.Value.up - 60) : -1;
            // 대조: 그 앞뒤로는 클릭이 들어와야(켜고 끄기 매크로가 살아 있음) '기다림'이라 할 수 있다.
            int beforeS = sh != null ? clicks.Count(t => t > sh.Value.down - 450 && t <= sh.Value.down) : -1;
            int afterS = sh != null ? clicks.Count(t => t >= sh.Value.up && t < sh.Value.up + 550) : -1;
            Check("Shift를 누르고 있는 동안에는 다른 매크로가 기다림(Shift+클릭이 되지 않게)", sDone && sh != null && duringS == 0 && beforeS >= 2 && afterS >= 2,
                sh != null ? $"Shift {sh.Value.up - sh.Value.down:F0}ms 동안 클릭 {duringS}번 · 직전 0.45초 {beforeS}번 · 직후 0.55초 {afterS}번" : "1초 넘는 Shift 누름을 못 봄");
            Check("누르고 있기 시험 뒤 켜고 끄기 매크로가 멈춤", stopped, stopped ? "멈춘 뒤 클릭 없음" : "멈춘 뒤에도 클릭이 들어옴");
            return stopped;
        }

        /// <summary>1초 넘게 눌렀다 뗀 Shift(앱의 누르고 있기). 단축키 주입의 짧은 Shift는 뺀다.</summary>
        private static (double down, double up)? ShiftHold(List<(double t, Key key, bool down)> keys)
        {
            double? downAt = null;
            foreach (var k in keys)
            {
                if (k.key != Key.LeftShift && k.key != Key.RightShift) continue;
                if (k.down) { if (downAt == null) downAt = k.t; }
                else if (downAt != null)
                {
                    if (k.t - downAt.Value >= 1000) return (downAt.Value, k.t);
                    downAt = null;
                }
            }
            return null;
        }

        // ---------------- 메뉴 막대 창에서 Alt 단축키 ----------------

        /// <summary>
        /// 메뉴 막대가 있는 창에서: 대조 1(Alt만 눌렀다 뗌)은 메뉴가 열리고, 대조 2(시험이 직접 건 Alt+F11, 가림 키 없음)는 어떤지,
        /// 앱의 Alt+F10(가림 키를 보냄)은 메뉴가 안 열리는지. 앱 매크로는 0.7초 뒤 단추를 더블클릭한다.
        /// </summary>
        private static void MenuBarAltCheck(MenuProbe probeMenu, Point btn, Point parkClear)
        {
            Park(parkClear);
            Thread.Sleep(900); // 앞 더블클릭 매크로가 끝나도록
            if (!probeMenu.Activate()) { Undetermined("메뉴 막대 창을 앞으로 못 가져와 건너뜀"); return; }
            if (WhyNotSafe() is string why) throw new AbortException("화면 상태가 바뀜: " + why);
            bool? altOnly = null, noMask = null, viaApp = null;

            if (GetForegroundWindow() != probeMenu.Handle) { Undetermined("메뉴 막대 창: Alt를 보내기 직전 앞 창이 바뀌어 건너뜀"); return; }
            new Win32InputSink().Send(new InputBatch().KeyDown(0x12).KeyUp(0x12));
            Thread.Sleep(300);
            altOnly = probeMenu.InMenuMode();
            if (altOnly == true && !probeMenu.CancelMenu()) throw new AbortException("메뉴 막대 창의 메뉴 모드가 풀리지 않아 그만둠");

            if (probeMenu.Activate())
            {
                bool reg = Ui(() => RegisterHotKey(_hwnd, 0x5A11, 0x0001 /*MOD_ALT*/ | 0x4000 /*MOD_NOREPEAT*/, 0x7A));
                if (!reg) Line("     (Alt+F11을 걸 수 없어 가림 키 없는 대조는 건너뜀)");
                else
                {
                    try
                    {
                        if (GetForegroundWindow() == probeMenu.Handle)
                        {
                            new Win32InputSink().Send(new InputBatch().KeyDown(0x12).KeyDown(0x7A).KeyUp(0x7A).KeyUp(0x12));
                            Thread.Sleep(300);
                            noMask = probeMenu.InMenuMode();
                            if (noMask == true && !probeMenu.CancelMenu()) throw new AbortException("메뉴 막대 창의 메뉴 모드가 풀리지 않아 그만둠");
                        }
                    }
                    finally
                    {
                        Ui(() => UnregisterHotKey(_hwnd, 0x5A11));
                    }
                }
            }

            if (probeMenu.Activate() && GetForegroundWindow() == probeMenu.Handle)
            {
                int c1 = Clicks();
                Inject(KeyDouble, btn, 150);
                Thread.Sleep(300);
                if (GetForegroundWindow() == probeMenu.Handle)
                {
                    viaApp = probeMenu.InMenuMode();
                    if (viaApp == true && !probeMenu.CancelMenu()) throw new AbortException("메뉴 막대 창의 메뉴 모드가 풀리지 않아 그만둠");
                }
                WaitFor(() => Clicks() - c1 >= 2, 3000);
                Thread.Sleep(400);
            }

            string detail = $"대조 Alt만: {Show(altOnly)} · 가림 키 없는 단축키(시험이 건 Alt+F11): {Show(noMask)} · 앱의 Alt+F10: {Show(viaApp)}";
            if (altOnly == true && viaApp != null)
                Check("메뉴 막대 창에서 Alt 단축키를 떼도 메뉴가 안 열림(가림 키)", viaApp == false, detail);
            else
                Undetermined("메뉴 막대 창 판정 못 함: " + detail);
            if (noMask != null)
                Line($"     이 조건(시험이 건 Alt+F11, 키를 한 묶음으로)에서 가림 키 없는 Alt 단축키는 메뉴를 {(noMask == true ? "열었다" : "열지 않았다")}. 앱의 F10 단축키와는 키가 달라 가림 키를 뺄 근거는 아니다.");
        }

        // ---------------- 창 위치 빈 곳 보정·숫자 칸 닫기 ----------------

        private static bool UserHotMacroRunning()
        {
            int sid = Process.GetCurrentProcess().SessionId;
            foreach (var p in Process.GetProcessesByName("HotMacro").Where(x => x.SessionId == sid))
            {
                string path = null;
                try { path = p.MainModule?.FileName; } catch (System.ComponentModel.Win32Exception) { } catch (InvalidOperationException) { }
                if (path == null || path.IndexOf(@"\HotMacroInteractive-", StringComparison.OrdinalIgnoreCase) < 0) return true;
            }
            return false;
        }

        /// <summary>
        /// 저장 위치를 모니터 사이 빈 곳(없는 배치면 화면 밖)으로 둔 휴대 모드 설정으로 실제 앱을 띄워,
        /// 보통 창은 보이는 자리로 옮겨 뜨는지, 최대화 창은 최대화로 뜨고 복원하면 보이는 자리인지 본다.
        /// 보통 창에서는 숫자 칸에 값을 넣고 Enter 없이 창을 닫으면(제목 줄 X와 같은 WM_CLOSE) 저장되는지도 본다.
        /// </summary>
        private static void AppPlacementChecks(string src)
        {
            if (UserHotMacroRunning()) { Undetermined("사용자의 HotMacro가 돌고 있어 창 위치 시험은 건너뜀"); return; }
            // 앞 단계가 중간에 끝나 시험용 앱이 남았으면 끝낸다(남아 있으면 새로 띄운 앱이 한 번만 실행 규칙으로 바로 끝난다).
            foreach (var old in Process.GetProcessesByName("HotMacro").Where(x => x.SessionId == Process.GetCurrentProcess().SessionId))
            {
                try { old.Kill(); old.WaitForExit(3000); Line("     (남은 시험용 HotMacro를 끝냄)"); }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            }
            ReleaseModifiers();
            var screens = System.Windows.Forms.Screen.AllScreens.Select(s => s.Bounds).ToList();
            bool Reachable(RECT r) => screens.Any(b => b.Contains(r.Left + 80, r.Top + 10)) || screens.Any(b => b.Contains(r.Left + (r.Right - r.Left) / 2, r.Top + 10));
            int vx = GetSystemMetrics(76), vy = GetSystemMetrics(77), vw = GetSystemMetrics(78), vh = GetSystemMetrics(79);
            var target = _gapPoint ?? new System.Drawing.Point(vx + vw + 400, vy + vh + 400);
            string where = _gapPoint.HasValue ? "모니터 사이 빈 곳" : "화면 밖(이 배치엔 빈 곳 없음)";
            if (!_gapPoint.HasValue) Undetermined("모니터 사이 빈 곳이 없는 배치라 창 빈 곳 보정 경로는 타지 못함(화면 밖 경우만 봄)");
            double dipPerPx = 96.0 / GetDpiForSystem();

            foreach (bool maximized in new[] { false, true })
            {
                var settings = new AppSettings { ShowToasts = false, StartDelaySec = 0, MinimizeToTray = false, Topmost = false, UpdateCheck = false };
                settings.WindowLeft = (target.X - 80) * dipPerPx;
                settings.WindowTop = (target.Y - 10) * dipPerPx;
                settings.WindowWidth = 900;
                settings.WindowHeight = 600;
                settings.WindowMaximized = maximized;
                var m = new Macro { Name = "숫자 칸 시험", IntervalMs = 777, Repeat = RepeatMode.Count, RepeatCount = 1 };
                m.Steps.Add(new MacroStep());
                settings.Macros.Add(m);
                settings.SelectedIndex = 0;

                string dir = Path.Combine(Path.GetTempPath(), "HotMacroInteractive-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                Process p = null;
                using (var job = new KillOnCloseJob())
                {
                    try
                    {
                        Directory.CreateDirectory(dir);
                        string exe = Path.Combine(dir, "HotMacro.exe");
                        string settingsPath = Path.Combine(dir, SettingsStore.PortableFileName);
                        File.Copy(src, exe);
                        File.WriteAllText(settingsPath, SettingsSerializer.ToJson(settings), new UTF8Encoding(false));
                        p = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = dir });
                        _appPid = p.Id;
                        job.Add(p);
                        IntPtr h = IntPtr.Zero;
                        for (int i = 0; i < 100 && h == IntPtr.Zero; i++) { Thread.Sleep(100); p.Refresh(); h = p.MainWindowHandle; }
                        if (h == IntPtr.Zero) { Check($"창 위치 시험 앱이 뜸({(maximized ? "최대화" : "보통")})", false, "창 없음"); continue; }
                        Thread.Sleep(1000);
                        if (maximized)
                        {
                            bool zoomed = IsZoomed(h);
                            ShowWindow(h, 9 /*SW_RESTORE*/);
                            Thread.Sleep(600);
                            GetWindowRect(h, out RECT r);
                            Check($"저장 위치가 {where}이고 최대화: 최대화로 뜨고 복원하면 보이는 자리", zoomed && Reachable(r),
                                $"최대화로 뜸 {(zoomed ? "예" : "아니오")} · 복원한 창 ({r.Left},{r.Top})~({r.Right},{r.Bottom})");
                            p.CloseMainWindow();
                            p.WaitForExit(6000);
                        }
                        else
                        {
                            GetWindowRect(h, out RECT r);
                            Check($"저장 위치가 {where}: 보이는 자리로 옮겨 뜸", Reachable(r),
                                $"저장 자리 ({target.X - 80},{target.Y - 10}) → 창 ({r.Left},{r.Top})~({r.Right},{r.Bottom})");
                            NumberBoxCloseCheck(p, h, settingsPath);
                        }
                    }
                    catch (IOException ex)
                    {
                        Check("창 위치 시험 준비", false, ex.Message);
                    }
                    finally
                    {
                        try
                        {
                            // 강제로 끝내면 알림 영역에 아이콘이 남으므로 창 닫기를 먼저 해 본다.
                            if (p != null && !p.HasExited && !(p.CloseMainWindow() && p.WaitForExit(3000))) { p.Kill(); p.WaitForExit(3000); }
                        }
                        catch (InvalidOperationException) { }
                        catch (System.ComponentModel.Win32Exception) { }
                        string log = Path.Combine(dir, "error.log");
                        if (File.Exists(log)) Check("창 위치 시험 앱 오류 기록 없음", false, File.ReadAllText(log));
                        _appPid = 0;
                        try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                    }
                }
            }
        }

        /// <summary>UI 자동화로 간격 칸(777)에 포커스를 주고 421을 넣은 뒤, Enter·Tab 없이 창을 닫는다(키 입력은 보내지 않음).</summary>
        private static void NumberBoxCloseCheck(Process p, IntPtr h, string settingsPath)
        {
            try
            {
                var root = AutomationElement.FromHandle(h);
                AutomationElement box = null;
                foreach (AutomationElement e in root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit)))
                {
                    if (e.TryGetCurrentPattern(ValuePattern.Pattern, out object vp) && ((ValuePattern)vp).Current.Value == "777") { box = e; break; }
                }
                if (box == null) { Check("숫자 칸에 쳐 놓고 Enter 없이 창 닫기 → 저장됨", false, "간격 칸(777)을 못 찾음"); return; }
                SetForegroundWindow(h); // 시험 창이 앞 창이라 넘겨줄 수 있다
                Thread.Sleep(300);
                box.SetFocus();
                Thread.Sleep(300);
                bool focused = (bool)box.GetCurrentPropertyValue(AutomationElement.HasKeyboardFocusProperty);
                ((ValuePattern)box.GetCurrentPattern(ValuePattern.Pattern)).SetValue("421");
                Thread.Sleep(900); // 반영됐다면 0.4초 뒤 저장되므로 그보다 넉넉히 기다린 뒤 파일을 본다
                string shown = ((ValuePattern)box.GetCurrentPattern(ValuePattern.Pattern)).Current.Value;
                int before = SettingsSerializer.FromJson(File.ReadAllText(settingsPath, Encoding.UTF8)).Macros[0].IntervalMs;
                if (shown != "421" || before != 777)
                {
                    Undetermined($"숫자 칸 닫기: 닫기 전 상태가 '칸 421·저장 777'이 아님(칸 {shown}, 저장 {before})");
                    p.CloseMainWindow();
                    p.WaitForExit(6000);
                    return;
                }
                p.CloseMainWindow(); // 제목 줄 X와 같은 WM_CLOSE
                bool closed = p.WaitForExit(6000);
                var saved = SettingsSerializer.FromJson(File.ReadAllText(settingsPath, Encoding.UTF8));
                int got = saved.Macros.Count > 0 ? saved.Macros[0].IntervalMs : -1;
                string detail = $"칸 포커스 {(focused ? "있음" : "없음")} · 닫기 전 저장 777 · 닫힘 {(closed ? "예" : "아니오")} · 닫은 뒤 저장된 간격 {got}ms(넣은 값 421)";
                if (!focused) Undetermined("숫자 칸 닫기(자동화로 키보드 포커스를 못 줌): " + detail);
                else Check("숫자 칸에 쳐 놓고 Enter 없이 창 닫기 → 저장됨", closed && got == 421, detail);
            }
            catch (Exception ex) when (ex is ElementNotAvailableException || ex is InvalidOperationException || ex is IOException || ex is ArgumentException)
            {
                Check("숫자 칸에 쳐 놓고 Enter 없이 창 닫기 → 저장됨", false, "UI 자동화 실패: " + ex.Message);
            }
        }

        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr h, uint flags);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
        [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr h, int id);
        [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr h);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] private static extern uint GetDpiForSystem();
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);

        /// <summary>
        /// 앱 매크로가 고정 좌표를 오래 누르는 동안 지켜본다: 그 자리 맨 위가 남의 창이거나 앞 창이 남의 창인 것이
        /// 세 번 잇달아(약 0.1초) 보이면 앱을 곧바로 끝낸다(누른 키는 시험 정리가 뗀다).
        /// </summary>
        private sealed class SpotWatch : IDisposable
        {
            private readonly Thread _thread;
            private volatile bool _stop;
            private volatile string _tripped;

            public SpotWatch(Point spot)
            {
                _thread = new Thread(() =>
                {
                    int bad = 0;
                    while (!_stop)
                    {
                        string why = null;
                        if (OwnerAt(spot) == "다른 창") why = "누르는 자리 맨 위가 다른 창";
                        else if (GetForegroundWindow() != IntPtr.Zero && !ForegroundIsOurs()) why = "앞 창이 다른 창";
                        bad = why == null ? 0 : bad + 1;
                        if (bad >= 3)
                        {
                            _tripped = why;
                            try { if (_appPid != 0) Process.GetProcessById(_appPid).Kill(); }
                            catch (ArgumentException) { }
                            catch (InvalidOperationException) { }
                            catch (System.ComponentModel.Win32Exception) { }
                            return;
                        }
                        Thread.Sleep(30);
                    }
                }) { IsBackground = true, Name = "누르는 자리 감시" };
                _thread.Start();
            }

            public string Tripped => _tripped;

            public void Dispose()
            {
                _stop = true;
                _thread.Join(1000);
            }
        }
    }
}
