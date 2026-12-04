using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using HotMacro.Engine;
using HotMacro.Model;
using HotMacro.Services;

namespace HotMacro.Tests
{
    /// <summary>
    /// 1.0.2 업데이트의 사용자 화면 시험. 새 버전 확인 주소를 127.0.0.1 가짜 서버로 바꿔 1.0.0으로 빌드한 옛 판
    /// (tests\make-update-old.ps1 → update-old\HotMacro.exe)을 휴대 모드로 띄워 처음 질문 '예' → 상태 줄 [업데이트] → 확인 '예'를
    /// 실제 클릭으로 누른다. 가짜 서버는 이 시험 폴더의 HotMacro.exe(발행할 빌드)를 새 판으로 내준다.
    /// 클릭은 그 자리 맨 위가 누를 단추일 때만 보내고, 아니면 누르지 않고 미판정으로 끝낸다.
    /// --update-dry(세션 0 미리 돌리기)는 실제 입력 대신 창 메시지·UI 자동화로 누르고 앞 창·단축키는 보지 않는다.
    /// 클릭 직전 확인은 미리 돌리기에서도 계산만 해 적는다(세션 0에서는 창이 안 보여 확인이 맞을 수 없다).
    /// </summary>
    internal static partial class InteractiveTests
    {
        private const int UpdateTestPort = 18765; // tests\make-update-old.ps1의 기본 포트와 같아야 한다

        /// <summary>세션 0 미리 돌리기: 실제 입력 대신 창 메시지·UI 자동화로 누르고, 앞 창·단축키 판정은 하지 않는다.</summary>
        private static bool _dryInput;

        /// <summary>미리 돌리기: 업데이트 흐름만.</summary>
        private static void UpdateOnly(string outDir)
        {
            try { UpdateFlow(outDir); }
            catch (Exception ex) { Check("업데이트 흐름 진행", false, ex.ToString()); }
            finally { Ui(() => Application.Current.Shutdown()); }
        }

        private static void UpdateFlow(string outDir)
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string oldSrc = Path.Combine(baseDir, "update-old", "HotMacro.exe");
            string newSrc = Path.Combine(baseDir, "HotMacro.exe");
            if (!File.Exists(oldSrc)) { Undetermined("업데이트: 옛 판(update-old\\HotMacro.exe)이 없어 건너뜀 — tests\\make-update-old.ps1로 만든다"); return; }
            if (UserHotMacroRunning()) { Undetermined("업데이트: 사용자의 HotMacro가 돌고 있어 건너뜀"); return; }
            if (!_dryInput && DescribeAwareness() != "PerMonitorV2") { Undetermined("업데이트: 시험 프로세스가 PerMonitorV2가 아니라 UI 자동화 좌표와 입력 좌표가 어긋날 수 있어 건너뜀"); return; }
            foreach (var left in Process.GetProcessesByName("HotMacro").Where(x => x.SessionId == Process.GetCurrentProcess().SessionId))
            {
                try { left.Kill(); left.WaitForExit(3000); Line("     (남은 시험용 HotMacro를 끝냄)"); }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            }
            Version oldVer = AssemblyName.GetAssemblyName(oldSrc).Version, newVer = AssemblyName.GetAssemblyName(newSrc).Version;
            string oldShort = UpdateService.Short(oldVer), newShort = UpdateService.Short(newVer);
            if (!UpdateService.IsNewer(newVer, oldVer)) { Undetermined($"업데이트: 새 판 {newShort}이 옛 판 {oldShort}보다 새것이 아니라 건너뜀"); return; }
            byte[] newBytes = File.ReadAllBytes(newSrc);
            string newSha = UpdateTests.Sha(newBytes), oldSha = UpdateTests.Sha(File.ReadAllBytes(oldSrc));
            if (oldSha == newSha) { Undetermined("업데이트: 옛 판과 새 판이 같은 파일이라 건너뜀"); return; }
            string tag = "v" + newShort;

            UpdateTests.FakeServer server;
            try { server = new UpdateTests.FakeServer(UpdateTestPort); }
            catch (SocketException ex) { Undetermined($"업데이트: 가짜 서버 포트 {UpdateTestPort}를 열지 못해 건너뜀({ex.SocketErrorCode})"); return; }

            string dlPath = $"/dl/{tag}/HotMacro.exe", cdnPath = "/cdn/HotMacro.exe?sig=update-test";
            server.Routes["/api/latest"] = () => UpdateTests.FakeServer.JsonResponse(
                UpdateTests.ReleaseJson(tag, url: server.Url(dlPath), size: newBytes.Length, digest: "sha256:" + newSha));
            server.Routes[dlPath] = () => UpdateTests.FakeServer.Redirect(server.Url(cdnPath));
            server.Routes[cdnPath] = () => UpdateTests.FakeServer.Response(200, "OK", newBytes);
            Line($"     업데이트 시험: 옛 판 {oldShort}(가짜 서버 127.0.0.1:{UpdateTestPort}) → 새 판 {newShort} {newBytes.Length}바이트 SHA256 {newSha.Substring(0, 16)}…");

            string dir = Path.Combine(Path.GetTempPath(), "HotMacroInteractive-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            string dirName = Path.GetFileName(dir);
            string exe = Path.Combine(dir, "HotMacro.exe");
            string settingsPath = Path.Combine(dir, SettingsStore.PortableFileName);
            Process a = null, b = null;
            using (server)
            using (var job = new KillOnCloseJob())
            {
                try
                {
                    // 질문 상자는 앱 창 위나 주 모니터 가운데에 뜬다. 맨 위 시험 창이 그 자리를 덮지 않게 오른쪽 아래로 옮긴다.
                    MoveTestWindowAside();
                    var btn = CenterOf(_button);
                    var box = CenterOf(_box);

                    // 단축키 판정의 바탕: 시험 쪽에서 걸리면(비어 있으면) 뒤에서 '다른 프로그램' 오류를 새 판이 건 것으로 볼 수 있다.
                    bool hotkeyFree = TryHoldHotkey(KeyCount, out string freeErr);
                    if (!hotkeyFree) Line($"     ({KeyCount.Display}를 이미 다른 프로그램이 씀: {freeErr} → 새 판 단축키 판정은 미판정)");

                    var settings = new AppSettings
                    {
                        ShowToasts = false,
                        StartDelaySec = 0,
                        MinimizeToTray = false,
                        Topmost = false,
                        // 모두 멈춤 단축키는 비운다: 걸지 못하면(다른 프로그램이 씀·세션 0) 그 안내가 상태 줄의 '업데이트했습니다'를 덮는다.
                        // 매크로는 3번 뒤 스스로 멈춘다.
                        StopAllHotkey = KeyCombo.None,
                        UpdateCheck = null, // 처음 실행 질문이 뜨게
                    };
                    settings.WindowLeft = 20;
                    settings.WindowTop = 20;
                    settings.WindowWidth = 900;
                    settings.WindowHeight = 600;
                    settings.Macros.Add(E2EMacro("업데이트 뒤 단축키", KeyCount, 3, 80, WaitStep(300), ClickAt(btn, returnCursor: true)));
                    Directory.CreateDirectory(dir);
                    File.Copy(oldSrc, exe);
                    File.WriteAllText(settingsPath, SettingsSerializer.ToJson(settings), new UTF8Encoding(false));

                    // 사람이 탐색기에서 띄울 때처럼 띄우는 쪽이 앞 프로세스이게: 시험 창 글 칸을 실제로 누른 뒤 띄운다.
                    if (!_dryInput)
                    {
                        if (!ClickOurs(box, "시험 창 글 칸")) return;
                        Thread.Sleep(300);
                        Line($"     옛 판을 띄우기 전 앞 창: {ForegroundOwner()}");
                    }
                    a = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = dir });
                    _appPid = a.Id;
                    if (!job.Add(a)) Line("     (작업 개체에 넣지 못함: 시험이 비정상으로 끝나면 실제 앱이 남을 수 있음)");
                    IntPtr mainA = IntPtr.Zero;
                    if (!WaitFor(() => (mainA = UpdateTests.FindMainWindow(a.Id)) != IntPtr.Zero, 15000))
                    {
                        Check("업데이트: 옛 판 창이 뜸", false, "15초 안에 창 없음");
                        return;
                    }

                    // 1. 처음 실행 질문 → '예'
                    IntPtr q = IntPtr.Zero;
                    bool asked = WaitFor(() => (q = FindDialog(a.Id, "새 버전이 나왔는지")) != IntPtr.Zero, 10000);
                    GetWindowRect(mainA, out RECT ra);
                    Check("업데이트: 처음 실행 때 새 버전을 확인할지 물음", asked,
                        (asked ? DescribeDialog(q) : "10초 안에 질문 상자 없음") + $" · 앱 창 ({ra.Left},{ra.Top})~({ra.Right},{ra.Bottom}) DPI {GetDpiForWindow(mainA)}");
                    if (!asked) return;
                    Thread.Sleep(400);
                    if (!PressDialogButton(q, 6 /*IDYES*/, "처음 질문")) return;

                    // 2. 곧바로 확인해 상태 줄에 알림
                    string notice = null;
                    bool shown = WaitFor(() => (notice = UpdateTests.FindText(mainA, $"새 버전({newShort})이 나왔습니다")) != null, 15000);
                    Check("업데이트: '예' 뒤 곧바로 확인해 상태 줄에 새 버전 알림", shown && notice.Contains("지금 " + oldShort),
                        shown ? $"“{notice}”" : "15초 안에 알림 없음 · 서버가 받은 요청: " + Requests(server));
                    if (!shown) return;
                    string ua;
                    lock (server.UserAgents) ua = server.UserAgents.FirstOrDefault();
                    Check("업데이트: 확인 요청의 User-Agent는 앱 이름·판만", ua == $"HotMacro/{oldShort} (update check)", ua ?? "없음");
                    Thread.Sleep(500);
                    CaptureWindow(mainA, Path.Combine(outDir, "update-banner.png"));

                    // 3. [업데이트] → 확인 '예'
                    if (!PressAppButton(mainA, "업데이트")) return;
                    IntPtr c = IntPtr.Zero;
                    bool confirm = WaitFor(() => (c = FindDialog(a.Id, $"새 버전({newShort})을 받아")) != IntPtr.Zero, 5000);
                    Check("업데이트: [업데이트]를 누르면 바꿔 끼울지 물음", confirm, confirm ? DescribeDialog(c) : "5초 안에 확인 상자 없음");
                    if (!confirm) return;
                    Thread.Sleep(400);
                    var sw = Stopwatch.StartNew();
                    if (!PressDialogButton(c, 6 /*IDYES*/, "업데이트 확인")) return;
                    // 여기서부터 새 판 창이 뜰 때까지는 어떤 입력도 보내지 않는다(앞 창 권한이 사라지지 않게).

                    // 4. 옛 판이 끝나고 새 판이 뜸
                    bool aExited = a.WaitForExit(20000);
                    long aExitMs = sw.ElapsedMilliseconds;
                    if (!aExited)
                    {
                        IntPtr err = FindDialog(a.Id, "업데이트하지 못했습니다");
                        Check("업데이트: 옛 판이 새 판을 띄우고 끝남", false, err != IntPtr.Zero ? "실패 안내: " + DialogText(err) : "20초 안에 안 끝남");
                        if (err != IntPtr.Zero) PressDialogButton(err, 7 /*IDNO: 받기 페이지를 열지 않음*/, "실패 안내");
                        return;
                    }
                    DateTime aStart = a.StartTime;
                    IntPtr mainB = IntPtr.Zero;
                    bool bUp = WaitFor(() => (b = b ?? FindTestApp(dirName, a.Id, aStart)) != null && (mainB = UpdateTests.FindMainWindow(b.Id)) != IntPtr.Zero, 30000);
                    long bMs = sw.ElapsedMilliseconds;
                    if (b != null) _appPid = b.Id;
                    Check("업데이트: 옛 판이 끝나고 새 판 창이 뜸", bUp,
                        $"확인 '예'부터 옛 판 끝남 {aExitMs}ms(끝 코드 {a.ExitCode}) · 새 판 창 {(bUp ? bMs + "ms" : "30초 안에 없음")}");
                    if (!bUp) return;

                    // 5. 새 판 창이 앞 창이 되는지. 사람이 '예'를 누르고 기다릴 때와 같은 조건: 옛 판이 앞 프로세스일 때 새 판에
                    //    앞 창 권한을 넘기고 끝나며, 그사이 입력이 없다. 그사이 다른 창을 쓰면 권한이 사라지는 것은 윈도우 규칙이다.
                    if (_dryInput) Line("     (미리 돌리기라 앞 창 판정은 하지 않음)");
                    else
                    {
                        int bId = b.Id;
                        bool fg = WaitFor(() => ForegroundPid() == bId, 3000);
                        Check("업데이트: 다시 뜬 새 판 창이 앞 창이 됨(그사이 입력 없음)", fg, "앞 창: " + ForegroundOwner());
                    }

                    // 6. 넘겨받기: 상태 줄 글, 전 판 치우기, 받은 파일, 설정
                    string done = null;
                    bool said = WaitFor(() => (done = UpdateTests.FindText(mainB, "업데이트했습니다")) != null, 10000);
                    Check("업데이트: 새 판 상태 줄에 '업데이트했습니다'", said && done.Contains(newShort), said ? $"“{done}”" : "10초 안에 없음");
                    bool oldGone = WaitFor(() => !File.Exists(exe + ".old"), 10000);
                    bool dlLeft = File.Exists(exe + ".download");
                    Check("업데이트: 넘겨받은 전 판(.old)을 치우고 받다 남은 파일 없음", oldGone && !dlLeft,
                        $"폴더: {string.Join(", ", Directory.GetFiles(dir).Select(Path.GetFileName))}");
                    string gotSha = UpdateTests.Sha(File.ReadAllBytes(exe));
                    bool served;
                    lock (server.UserAgents) served = server.Paths.Contains(dlPath) && server.Paths.Contains(cdnPath);
                    Check("업데이트: 가짜 서버에서 받은 파일로 바뀜(지문 같음)", gotSha == newSha && served,
                        $"SHA256 {gotSha.Substring(0, 16)}… (기대 {newSha.Substring(0, 16)}…, 옛 판 {oldSha.Substring(0, 16)}…) · 서버가 받은 요청: {Requests(server)}");
                    var saved = ReadSettings(settingsPath);
                    Check("업데이트: 설정이 이어짐(확인 켬·매크로·단축키)",
                        saved != null && saved.UpdateCheck == true && saved.Macros.Count == 1 && saved.Macros[0].Hotkey == KeyCount,
                        saved == null ? "설정 파일을 못 읽음" : $"확인 {(saved.UpdateCheck?.ToString() ?? "null")} · 매크로 {saved.Macros.Count}개 · 단축키 {(saved.Macros.Count > 0 ? saved.Macros[0].Hotkey.Display : "-")}");

                    // 7. 새 판이 단축키를 다시 걸고 매크로가 도는지
                    if (_dryInput) Line("     (미리 돌리기라 단축키 판정은 하지 않음)");
                    else if (!hotkeyFree) Undetermined($"업데이트: {KeyCount.Display}를 시험 전부터 다른 프로그램이 써서 새 판 단축키는 판정 못 함");
                    else UpdatedHotkeyCheck(btn, box);

                    Thread.Sleep(300);
                    CaptureWindow(mainB, Path.Combine(outDir, "update-after.png"));
                    // 새 판은 시작할 때 실제 GitHub를 한 번 확인한다(옛 판이 새 판을 찾으면 마지막 확인 시각을 비우므로). 결과만 적는다.
                    var after = ReadSettings(settingsPath);
                    Line($"     새 판의 실제 GitHub 확인: 마지막 확인 시각 {(after?.LastUpdateCheckUtc?.ToString("u") ?? "없음(아직 안 했거나 실패)")}" +
                         $" · 상태 줄 새 버전 알림 {(UpdateTests.FindText(mainB, "새 버전(") ?? "없음")}");

                    // 8. 닫기
                    PostMessage(mainB, 0x0010 /*WM_CLOSE*/, IntPtr.Zero, IntPtr.Zero);
                    bool closed = b.WaitForExit(6000);
                    Check("업데이트: 새 판이 창 닫기로 끝남", closed, closed ? "끝남" : "6초 안에 안 끝남"); // 직접 띄우지 않은 프로세스라 끝 코드는 못 읽음
                }
                finally
                {
                    int aPid = a?.Id ?? 0, bPid = b?.Id ?? 0;
                    foreach (var proc in new[] { a, b })
                    {
                        if (proc == null) continue;
                        try { if (!proc.HasExited) { proc.Kill(); proc.WaitForExit(3000); } }
                        catch (InvalidOperationException) { }
                        catch (System.ComponentModel.Win32Exception) { }
                    }
                    var heldAtKill = ModifiersDown();
                    ReleaseModifiers();
                    string log = Path.Combine(dir, "error.log");
                    if (Directory.Exists(dir))
                        Check("업데이트: 앱 오류 기록 없음", !File.Exists(log), File.Exists(log) ? File.ReadAllText(log) : "error.log 없음");
                    var leftIds = Process.GetProcessesByName("HotMacro").Select(x => x.Id).Where(id => (aPid != 0 && id == aPid) || (bPid != 0 && id == bPid)).ToList();
                    Check("업데이트: 시험용 HotMacro가 남지 않음", leftIds.Count == 0, leftIds.Count == 0 ? "남은 프로세스 없음" : "남음: " + string.Join(",", leftIds));
                    if (!_dryInput)
                        Check("업데이트: 끝나고 눌린 키 없음", heldAtKill.Count == 0, heldAtKill.Count == 0 ? "모두 떼어짐" : "눌린 키: " + string.Join(",", heldAtKill.Select(v => "0x" + v.ToString("X2"))));
                    _appPid = 0;
                    for (int i = 0; i < 10 && Directory.Exists(dir); i++)
                    {
                        try { Directory.Delete(dir, true); }
                        catch (IOException) { Thread.Sleep(300); }
                        catch (UnauthorizedAccessException) { Thread.Sleep(300); }
                    }
                }
            }
        }

        /// <summary>시험 쪽에서 그 단축키를 걸어 보고 곧바로 푼다. 걸렸으면(비어 있었으면) true.</summary>
        private static bool TryHoldHotkey(KeyCombo k, out string error)
        {
            string err = null;
            bool mine;
            HotkeyManager hk = Ui(() => new HotkeyManager());
            try
            {
                mine = Ui(() => hk.TryRegister(k, () => { }, out err));
                Ui(() => hk.UnregisterAll());
            }
            finally
            {
                Ui(() => hk.Dispose());
            }
            error = err;
            return mine;
        }

        /// <summary>
        /// 새 판이 단축키를 다시 걸었는지(시험 전에 비어 있던 조합을 이쪽에서 걸면 '다른 프로그램'이어야 함)와,
        /// 그 단축키로 매크로가 시험 단추를 3번 누르는지. 단축키의 수식키는 앞 창으로 가므로,
        /// 앞 창이 시험 창·새 판이 아니면 먼저 시험 창을 눌러 앞으로 가져온다(그 자리가 시험 창일 때만).
        /// </summary>
        private static void UpdatedHotkeyCheck(Point btn, Point box)
        {
            bool mine = TryHoldHotkey(KeyCount, out string err);
            bool held = !mine && err != null && err.Contains("다른 프로그램");
            Check($"업데이트: 새 판이 단축키 {KeyCount.Display}를 다시 걸었음", held, held ? err : mine ? "시험 쪽에서 걸려 버림(새 판이 안 걸었음)" : err);
            if (!held) return;
            if (!ForegroundIsOurs())
            {
                Line($"     (단축키를 보내기 전 앞 창이 {ForegroundOwner()}라 시험 창을 눌러 앞으로 가져옴)");
                if (!ClickOurs(box, "시험 창 글 칸")) return;
                Thread.Sleep(300);
            }
            Park(new Point(btn.X + 40, btn.Y + 20));
            int c0 = Clicks();
            Inject(KeyCount, btn);
            WaitFor(() => Clicks() - c0 >= 3, 4000);
            Thread.Sleep(500);
            Check("업데이트: 새 판에서 단축키로 매크로가 돎(시험 단추 3번)", Clicks() - c0 == 3, $"클릭 +{Clicks() - c0}");
        }

        /// <summary>맨 위 시험 창을 주 모니터 작업 영역 오른쪽 아래로 옮긴다(크기는 그대로).</summary>
        private static void MoveTestWindowAside()
        {
            var wa = System.Windows.Forms.Screen.PrimaryScreen.WorkingArea;
            Ui(() =>
            {
                _win.WindowState = WindowState.Normal;
                GetWindowRect(_hwnd, out RECT r);
                int w = r.Right - r.Left, h = r.Bottom - r.Top;
                SetWindowPos(_hwnd, new IntPtr(-1) /*HWND_TOPMOST*/, wa.Right - w - 30, wa.Bottom - h - 30, 0, 0, 0x0001 /*NOSIZE*/ | 0x0010 /*NOACTIVATE*/);
            });
            Thread.Sleep(400);
            GetWindowRect(_hwnd, out RECT now);
            Line($"     시험 창을 옮김: ({now.Left},{now.Top})~({now.Right},{now.Bottom}) · 주 모니터 작업 영역 ({wa.Left},{wa.Top})~({wa.Right},{wa.Bottom})");
        }

        /// <summary>시험 창 안 한 점을 실제로 누른다. 그 자리 맨 위가 시험 창이 아니면 누르지 않고 미판정으로 적고 false.</summary>
        private static bool ClickOurs(Point p, string what)
        {
            if (WhyNotSafe() is string why) throw new AbortException("화면 상태가 바뀜: " + why);
            if (OwnerAt(p) != "시험 창")
            {
                Undetermined($"업데이트: {what} 자리 맨 위가 시험 창이 아니어서 누르지 않고 그만둠");
                return false;
            }
            new Win32InputSink().Send(new InputBatch().MoveTo((int)p.X, (int)p.Y).ButtonDown(ClickButton.Left).ButtonUp(ClickButton.Left));
            return true;
        }

        /// <summary>
        /// 대화 상자 단추를 누른다. 실제 입력은 그 단추 가운데의 맨 위 창이 바로 그 단추일 때만 한 묶음(이동·누름·뗌)으로 보낸다.
        /// 가려졌으면 누르지 않고 미판정으로 적고 false. 미리 돌리기는 확인을 계산해 적은 뒤 창 메시지로 누른다.
        /// </summary>
        private static bool PressDialogButton(IntPtr dlg, int id, string what)
        {
            IntPtr button = GetDlgItem(dlg, id);
            if (button == IntPtr.Zero) throw new InvalidOperationException($"{what}: 단추({id})를 못 찾음");
            GetWindowRect(button, out RECT r);
            int x = (r.Left + r.Right) / 2, y = (r.Top + r.Bottom) / 2;
            IntPtr top = WindowFromPoint(new POINT { X = x, Y = y });
            if (_dryInput)
            {
                Line($"     (미리 돌리기: {what} 단추 ({x},{y}) 맨 위 창 {(top == button ? "그 단추" : "다른 창 " + top)}. 창 메시지로 누름)");
                PostMessage(dlg, 0x0111 /*WM_COMMAND*/, new IntPtr(id), button);
                return true;
            }
            if (WhyNotSafe() is string why) throw new AbortException("화면 상태가 바뀜: " + why);
            if (top != button)
            {
                Undetermined($"업데이트: {what} 단추 자리({x},{y}) 맨 위가 그 단추가 아니어서({DescribeOwner(top)}) 누르지 않고 그만둠");
                return false;
            }
            new Win32InputSink().Send(new InputBatch().MoveTo(x, y).ButtonDown(ClickButton.Left).ButtonUp(ClickButton.Left));
            return true;
        }

        /// <summary>
        /// 앱 창의 WPF 단추를 이름으로 찾아 누른다. 실제 입력은 그 자리 맨 위가 그 앱 창이고 UI 자동화로 본 그 자리 요소가
        /// 그 단추(또는 그 안)일 때만 보낸다. 아니면 누르지 않고 미판정으로 적고 false.
        /// </summary>
        private static bool PressAppButton(IntPtr main, string name)
        {
            var root = AutomationElement.FromHandle(main);
            var el = root.FindFirst(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                new PropertyCondition(AutomationElement.NameProperty, name)));
            if (el == null) throw new InvalidOperationException($"앱 창에서 '{name}' 단추를 못 찾음");
            Rect r = el.Current.BoundingRectangle;
            int x = (int)(r.Left + r.Width / 2), y = (int)(r.Top + r.Height / 2);
            IntPtr topRoot = GetAncestor(WindowFromPoint(new POINT { X = x, Y = y }), 2 /*GA_ROOT*/);
            bool inside = false;
            try { inside = IsOrInside(AutomationElement.FromPoint(new Point(x, y)), el); }
            catch (ElementNotAvailableException) { }
            if (_dryInput)
            {
                Line($"     (미리 돌리기: '{name}' 단추 ({x},{y}) 맨 위 창 {(topRoot == main ? "그 앱 창" : "다른 창 " + topRoot)} · 그 자리 요소 {(inside ? "그 단추" : "다른 것")}. UI 자동화로 누름)");
                ((InvokePattern)el.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
                return true;
            }
            if (WhyNotSafe() is string why) throw new AbortException("화면 상태가 바뀜: " + why);
            if (topRoot != main || !inside)
            {
                Undetermined($"업데이트: '{name}' 단추 자리({x},{y})가 {(topRoot != main ? "다른 창(" + DescribeOwner(topRoot) + ")에 가려짐" : "그 단추가 아님")}이라 누르지 않고 그만둠");
                return false;
            }
            new Win32InputSink().Send(new InputBatch().MoveTo(x, y).ButtonDown(ClickButton.Left).ButtonUp(ClickButton.Left));
            return true;
        }

        private static bool IsOrInside(AutomationElement at, AutomationElement target)
        {
            var walker = TreeWalker.RawViewWalker;
            for (int i = 0; at != null && i < 8; i++, at = walker.GetParent(at))
                if (Automation.Compare(at, target)) return true;
            return false;
        }

        /// <summary>그 프로세스의 대화 상자(#32770) 중 글이 prefix로 시작하는 것. 사용자 화면에서는 보이는 것만(세션 0에서는 늘 안 보임).</summary>
        private static IntPtr FindDialog(int pid, string prefix)
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows((h, _) =>
            {
                GetWindowThreadProcessId(h, out uint wp);
                if (wp != (uint)pid || ClassOf(h) != "#32770" || (!_dryInput && !IsWindowVisible(h))) return true;
                if (!DialogText(h).StartsWith(prefix, StringComparison.Ordinal)) return true;
                found = h;
                return false;
            }, IntPtr.Zero);
            return found;
        }

        /// <summary>대화 상자 안 글 칸(Static)의 글을 이어 붙인다(다른 프로세스 컨트롤이라 WM_GETTEXT로 읽음).</summary>
        private static string DialogText(IntPtr dlg)
        {
            var sb = new StringBuilder();
            EnumChildWindows(dlg, (h, _) =>
            {
                if (ClassOf(h) == "Static") sb.Append(TextOf(h));
                return true;
            }, IntPtr.Zero);
            return sb.ToString();
        }

        private static string DescribeDialog(IntPtr dlg)
        {
            GetWindowRect(dlg, out RECT r);
            GetWindowRect(_hwnd, out RECT t);
            bool overlap = r.Left < t.Right && t.Left < r.Right && r.Top < t.Bottom && t.Top < r.Bottom;
            string fg = _dryInput ? "" : $" · 앞 창 {(GetForegroundWindow() == dlg ? "예" : "아니오(" + ForegroundOwner() + ")")}";
            string text = DialogText(dlg).Replace("\r", "").Replace("\n", " ");
            return $"상자 ({r.Left},{r.Top})~({r.Right},{r.Bottom}){fg} · 시험 창과 {(overlap ? "겹침" : "안 겹침")} · “{(text.Length > 50 ? text.Substring(0, 50) + "…" : text)}”";
        }

        private static string ClassOf(IntPtr h)
        {
            var sb = new StringBuilder(256);
            GetClassName(h, sb, sb.Capacity);
            return sb.ToString();
        }

        private static string TextOf(IntPtr h)
        {
            var sb = new StringBuilder(4096);
            return SendMessageTimeout(h, 0x000D /*WM_GETTEXT*/, new IntPtr(sb.Capacity), sb, 0x2 /*SMTO_ABORTIFHUNG*/, 1000, out _) == IntPtr.Zero ? "" : sb.ToString();
        }

        private static int ForegroundPid()
        {
            GetWindowThreadProcessId(GetForegroundWindow(), out uint pid);
            return (int)pid;
        }

        private static string ForegroundOwner() => DescribeOwner(GetForegroundWindow());

        /// <summary>창의 주인(다른 프로그램이면 프로세스 이름만, 창 제목은 적지 않음).</summary>
        private static string DescribeOwner(IntPtr h)
        {
            if (h == IntPtr.Zero) return "없음";
            if (h == _hwnd) return "시험 창";
            GetWindowThreadProcessId(h, out uint wp);
            int pid = (int)wp;
            if (pid == Process.GetCurrentProcess().Id) return "시험 프로세스의 다른 창";
            if (_appPid != 0 && pid == _appPid) return $"HotMacro({ClassOf(h)})";
            try
            {
                using (var p = Process.GetProcessById(pid)) return $"다른 프로그램({p.ProcessName})";
            }
            catch (ArgumentException) { return "다른 프로그램(끝남)"; }
        }

        /// <summary>
        /// 같은 세션에서 옛 판(notPid)이 아니고 그보다 늦게 시작한 HotMacro 중 경로에 그 시험 폴더 이름이 든 것.
        /// 경로를 못 읽으면(막 시작해 모듈을 못 읽음) 다음 번에 다시 본다.
        /// </summary>
        private static Process FindTestApp(string dirName, int notPid, DateTime notBefore)
        {
            int sid = Process.GetCurrentProcess().SessionId;
            foreach (var x in Process.GetProcessesByName("HotMacro"))
            {
                bool match = false;
                try
                {
                    if (x.SessionId == sid && x.Id != notPid && x.StartTime >= notBefore)
                    {
                        string path = x.MainModule?.FileName;
                        match = path != null && path.IndexOf(dirName, StringComparison.OrdinalIgnoreCase) >= 0;
                    }
                }
                catch (System.ComponentModel.Win32Exception) { }
                catch (InvalidOperationException) { }
                if (match) return x;
                x.Dispose();
            }
            return null;
        }

        /// <summary>앱이 쓰는 중일 수 있어 몇 번 다시 읽는다. 못 읽으면 null.</summary>
        private static AppSettings ReadSettings(string path)
        {
            for (int i = 0; i < 5; i++)
            {
                try { return SettingsSerializer.FromJson(File.ReadAllText(path, Encoding.UTF8)); }
                catch (IOException) { Thread.Sleep(200); }
            }
            return null;
        }

        private static string Requests(UpdateTests.FakeServer server)
        {
            lock (server.UserAgents)
                return server.Paths.Count == 0 ? "없음" : string.Join(", ", server.Paths.GroupBy(p => p).Select(g => $"{g.Key}×{g.Count()}"));
        }

        private delegate bool EnumChildProc(IntPtr h, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumChildProc cb, IntPtr lParam);
        [DllImport("user32.dll")] private static extern IntPtr GetDlgItem(IntPtr dlg, int id);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder name, int max);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr h, int msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessageTimeout(IntPtr h, int msg, IntPtr wParam, StringBuilder lParam, int flags, int timeoutMs, out IntPtr result);
    }
}
