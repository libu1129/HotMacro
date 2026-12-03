using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Threading;
using HotMacro.Engine;
using HotMacro.Model;
using HotMacro.Services;
using HotMacro.Views.Controls;

namespace HotMacro.Tests
{
    /// <summary>화면 없이 도는 시험: 모델·JSON·설정 파일·실행기·타이머.</summary>
    internal static class CoreTests
    {
        public static void RunAll()
        {
            Console.WriteLine("[모델·글자]");
            T.Run("단축키 문자열 왕복", KeyComboRoundTrip);
            T.Run("단축키 규칙", HotkeyRuleCases);
            T.Run("시간 글자", TimeTextCases);
            T.Run("간격 단위 고르기", IntervalUnitCases);
            T.Run("단계 요약 글", StepSummaries);
            T.Run("저장 알림: 저장할 값만", ChangeNotifications);

            Console.WriteLine("[JSON·설정 파일]");
            T.Run("JSON 읽기·쓰기 왕복", JsonRoundTrip);
            T.Run("JSON 깨진 글 거절", JsonErrors);
            T.Run("설정 왕복(모든 단계 종류)", SettingsRoundTrip);
            T.Run("설정: 없는 값은 기본값, 모르는 값은 무시", SettingsDefaults);
            T.Run("설정 파일: 저장·.bak·깨진 파일 복구", SettingsStoreFiles);
            T.Run("설정 파일: 더 새 판이 만든 파일은 원본을 남김", SettingsNewerVersion);
            T.Run("설정 파일: 모양이 틀린 값은 기본값으로 바꾸되 알리고 원본을 남김", SettingsPartialProblems);
            T.Run("글자 한도에서 이모지를 반으로 가르지 않음", TextLimitKeepsSurrogates);
            T.Run("설정 파일: 잠깐 잠기면 다시 읽고, 끝내 못 읽고 사본도 못 남기면 덮어쓰지 않음", SettingsLockedFile);
            T.Run("창: 저장 위치가 모니터 사이 빈 곳이면 옮김(제목 줄 판정)", () =>
            {
                // 왼쪽 2560x1440, 오른쪽 1920x1080을 위로 맞춰 둔 배치: 오른쪽 아래(2560~4480, 1080~1440)는 빈 곳
                Func<int, int, bool> on = (x, y) => (x >= 0 && x < 2560 && y >= 0 && y < 1440) || (x >= 2560 && x < 4480 && y >= 0 && y < 1080);
                T.True(Views.MainWindow.TitleBarReachable(100, 100, 1000, on), "왼쪽 모니터 안");
                T.True(!Views.MainWindow.TitleBarReachable(3000, 1200, 3900, on), "빈 곳");
                T.True(Views.MainWindow.TitleBarReachable(2000, 1200, 2900, on), "제목 줄 왼쪽이 왼쪽 모니터에 걸침");
                T.True(Views.MainWindow.TitleBarReachable(2400, 1200, 3300, on) == true, "왼쪽 끝 근처 점이 왼쪽 모니터 안(2480)");
                T.True(!Views.MainWindow.TitleBarReachable(-2000, 100, -1100, on), "모니터 밖 왼쪽");
            });
            T.Run("창: 저장 위치가 어느 모니터에도 없으면 보이기 전에 옮기고, 최대화는 그 뒤에 건다(실제 창)", WindowPlaceOnScreen);
            T.Run("매크로 순서 바꾸기는 지운 것으로 보지 않음(돌던 매크로를 멈추지 않음)", MacroListChanges);
            T.Run("창: 최대화한 채 최소화하고 끝내도 최대화를 기억", () =>
            {
                T.True(Views.MainWindow.KeepMaximized(System.Windows.WindowState.Minimized, true), "최소화 중이면 앞서 저장한 값(최대화)");
                T.True(!Views.MainWindow.KeepMaximized(System.Windows.WindowState.Minimized, false), "최소화 중이면 앞서 저장한 값(보통)");
                T.True(Views.MainWindow.KeepMaximized(System.Windows.WindowState.Maximized, false), "최대화");
                T.True(!Views.MainWindow.KeepMaximized(System.Windows.WindowState.Normal, true), "보통");
            });
            T.Run("한 번만 실행: 두 번째 실행은 앞 실행이 창을 불러왔다는 알림을 받고 끝남", SingleInstanceHandshake);

            Console.WriteLine("[실행기(가짜 입력)]");
            T.RunTimed("왼쪽 클릭 5번·10ms 간격", RunClickCount);
            T.Run("정한 좌표 더블클릭 + 커서 되돌리기는 한 묶음", RunFixedDoubleReturn);
            T.Run("시작할 때 커서 위치에 고정", RunStartPoint);
            T.Run("키 조합 순서(Ctrl+C)", RunKeyCombo);
            T.Run("글자: 한글·줄바꿈·이모지", RunText);
            T.Run("휠 위로 3칸 + 되돌리기", RunWheel);
            T.Run("누르고 있는 중 멈추면 떼고 끝남", RunHoldCancel);
            T.Run("자기 창 위 클릭·키는 건너뜀", RunOwnWindowSkip);
            T.Run("입력 실패면 오류로 멈춤", RunSendError);
            T.Run("어느 화면에도 없는 정한 좌표는 누르지 않고 센다", RunOffScreenSkip);
            T.Run("일부만 들어갔으면 들어간 것 중 아직 눌린 것만 뗌(글자 포함)", PartialSendRelease);
            T.Run("동작이 없으면 오류", RunEmpty);
            T.RunTimed("수식키를 뗄 때까지 기다림", RunWaitModifiers);
            T.RunTimed("단계별 기다림", RunPerStepDelay);
            T.RunTimed("1ms 간격 1000번에 오차가 쌓이지 않음", RunNoDrift);
            T.Run("다른 매크로가 문을 쥐었다 놓아도 클릭이 붙지 않음", RunGateNoBurst);
            T.Run("키를 누르고 있는 동안에도 다른 매크로는 계속 돎", RunKeyHoldDoesNotBlock);
            T.Run("시작 자리 클릭 뒤 지금 커서로 되돌리기", RunStartPointReturn);
            T.RunTimed("무한 반복을 멈춤", RunInfiniteStop);
            T.Run("두 매크로 동시: 한 단계씩 섞이지 않음", RunConcurrentGate);
            T.Run("실행 중 편집은 돌던 실행에 영향 없음", RunSnapshot);
            T.Run("시작·멈춤 관리: 단축키로 켜고 다시 눌러 멈추면 쉼 상태로", ControllerToggle);
            T.Run("시작·멈춤 관리: 창 버튼 카운트다운 중 멈추면 시작하지 않음", ControllerCountdownStop);
            T.Run("시작·멈춤 관리: 화면 밖 건너뜀이 결과 글에 남음", ControllerOffScreenResult);
            T.Run("시작·멈춤 관리: 예상하지 못한 오류는 예외째 넘겨 기록하게 함(입력 실패는 아님)", ControllerUnexpectedError);

            Console.WriteLine("[윈도우 경계]");
            T.Run("정규화 좌표 변환이 같은 픽셀로 돌아옴", AbsoluteMapping);
            T.Run("세션 0: SendInput은 오류 5(구조체 크기 문제 아님)", Session0SendInput);
            T.RunTimed("정밀 대기 오차", WaiterPrecision);
        }

        // ---------------- 모델·글자 ----------------

        private static void KeyComboRoundTrip()
        {
            var cases = new[]
            {
                (new KeyCombo(KeyMods.Ctrl | KeyMods.Shift, 0x75), "Ctrl+Shift+F6", "Ctrl + Shift + F6"),
                (new KeyCombo(KeyMods.Alt, 0x41), "Alt+A", "Alt + A"),
                (new KeyCombo(KeyMods.None, 0x13), "Pause", "Pause"),
                (new KeyCombo(KeyMods.Ctrl, 0x6B), "Ctrl+NumAdd", "Ctrl + Num +"),
                (new KeyCombo(KeyMods.Ctrl, 0xBB), "Ctrl+OemPlus", "Ctrl + ="),
                (new KeyCombo(KeyMods.None, 0x25), "Left", "←"),
                (new KeyCombo(KeyMods.Ctrl, 0xE7), "Ctrl+VKE7", "Ctrl + 키 0xE7"),
            };
            foreach (var (combo, storage, display) in cases)
            {
                T.Eq(storage, combo.ToStorage(), "저장 글");
                T.Eq(display, combo.Display, "화면 글");
                T.Eq(combo, KeyCombo.Parse(storage), "다시 읽기 " + storage);
            }
            T.Eq(KeyCombo.None, KeyCombo.Parse(""), "빈 글");
            T.Eq(KeyCombo.None, KeyCombo.Parse("Ctrl+"), "키 없음");
            T.Eq(KeyCombo.None, KeyCombo.Parse("Hyper+F1"), "모르는 수식키");
            T.Eq(KeyCombo.None, KeyCombo.Parse("Ctrl+NoSuchKey"), "모르는 키");
            T.Eq(new KeyCombo(KeyMods.Ctrl, 0x41), KeyCombo.Parse("control+a"), "대소문자·control");
            T.Eq("없음", KeyCombo.None.Display, "없음 표시");
        }

        private static void HotkeyRuleCases()
        {
            T.True(HotkeyRules.Check(new KeyCombo(KeyMods.None, 0x75)) == null, "F6 단독은 됨");
            T.True(HotkeyRules.Check(new KeyCombo(KeyMods.None, 0x13)) == null, "Pause 단독은 됨");
            T.True(HotkeyRules.Check(new KeyCombo(KeyMods.Ctrl, 0x41)) == null, "Ctrl+A는 됨");
            T.True(HotkeyRules.Check(new KeyCombo(KeyMods.Alt, 0x31)) == null, "Alt+1은 됨");
            T.True(HotkeyRules.Check(new KeyCombo(KeyMods.None, 0x7B)) != null, "F12는 안 됨");
            T.True(HotkeyRules.Check(new KeyCombo(KeyMods.Ctrl, 0x7B)) != null, "Ctrl+F12도 안 됨");
            T.True(HotkeyRules.Check(new KeyCombo(KeyMods.Win, 0x75)) != null, "Win 조합은 안 됨");
            T.True(HotkeyRules.Check(new KeyCombo(KeyMods.Alt, 0x73)) != null, "Alt+F4는 안 됨(창 닫기)");
            T.True(HotkeyRules.Check(new KeyCombo(KeyMods.Alt | KeyMods.Shift, 0x73)) == null, "Alt+Shift+F4는 됨");
            T.True(HotkeyRules.Check(new KeyCombo(KeyMods.Ctrl, 0x73)) == null, "Ctrl+F4는 됨");
            T.True(HotkeyRules.Check(new KeyCombo(KeyMods.None, 0x41)) != null, "A 단독은 안 됨");
            T.True(HotkeyRules.Check(new KeyCombo(KeyMods.Shift, 0x41)) != null, "Shift+A는 안 됨");
            T.True(HotkeyRules.Check(new KeyCombo(KeyMods.None, 0x20)) != null, "Space 단독은 안 됨");
            T.True(HotkeyRules.Check(new KeyCombo(KeyMods.None, 0x1B)) != null, "Esc 단독은 안 됨");
            T.True(HotkeyRules.Check(new KeyCombo(KeyMods.None, 0x65)) != null, "숫자판 5 단독은 안 됨");
            T.True(HotkeyRules.Check(new KeyCombo(KeyMods.Ctrl, 0x11)) != null, "수식키만은 안 됨");
        }

        private static void TimeTextCases()
        {
            T.Eq("100ms", TimeText.Format(100));
            T.Eq("1초", TimeText.Format(1000));
            T.Eq("1.5초", TimeText.Format(1500));
            T.Eq("1.05초", TimeText.Format(1050));
            T.Eq("1분", TimeText.Format(60_000));
            T.Eq("1분 30초", TimeText.Format(90_000));
            T.Eq("1분 0.5초", TimeText.Format(60_500));
            T.Eq("1시간", TimeText.Format(3_600_000));
            T.Eq("2시간 30분", TimeText.Format(9_000_000));
            T.Eq("초당 약 10번", TimeText.Rate(100));
            T.Eq("초당 약 1000번", TimeText.Rate(1));
            T.Eq("초당 약 2.5번", TimeText.Rate(400));
            T.Eq("분당 약 30번", TimeText.Rate(2000));
            T.Eq("", TimeText.Rate(120_000));
        }

        private static void IntervalUnitCases()
        {
            T.Eq(0, IntervalEditor.PickUnit(1));
            T.Eq(0, IntervalEditor.PickUnit(100));
            T.Eq(0, IntervalEditor.PickUnit(999));
            T.Eq(1, IntervalEditor.PickUnit(1000));
            T.Eq(1, IntervalEditor.PickUnit(1500));
            T.Eq(0, IntervalEditor.PickUnit(1050));
            T.Eq(2, IntervalEditor.PickUnit(60_000));
            T.Eq(1, IntervalEditor.PickUnit(90_000));
            T.Eq(2, IntervalEditor.PickUnit(3_600_000));
        }

        private static void StepSummaries()
        {
            T.Eq("왼쪽 클릭 · 현재 커서 위치", new MacroStep().Summary);
            T.Eq("오른쪽 더블클릭 · (100, -20) · 커서 되돌림",
                new MacroStep { Button = ClickButton.Right, ClickCount = 2, Position = PositionMode.Fixed, X = 100, Y = -20, ReturnCursor = true }.Summary);
            T.Eq("왼쪽 클릭 · 시작할 때 커서 위치 · 500ms 누름",
                new MacroStep { Position = PositionMode.StartPoint, HoldMs = 500 }.Summary);
            T.Eq("키 Ctrl + C", new MacroStep { Kind = StepKind.Key, Key = new KeyCombo(KeyMods.Ctrl, 0x43) }.Summary);
            T.Eq("키 (정하지 않음)", new MacroStep { Kind = StepKind.Key }.Summary);
            T.Eq("글자 입력 · “안녕⏎하세요”", new MacroStep { Kind = StepKind.Text, Text = "안녕\r\n하세요" }.Summary);
            T.Eq("휠 아래로 3칸 · 현재 커서 위치", new MacroStep { Kind = StepKind.Wheel }.Summary);
            T.Eq("마우스 이동 · (5, 6)", new MacroStep { Kind = StepKind.Move, Position = PositionMode.Fixed, X = 5, Y = 6 }.Summary);
            var s = new MacroStep();
            T.Eq("기본", s.DelayText);
            s.DelayMs = 1500;
            T.Eq("1.5초", s.DelayText);
            T.True(!s.UseDefaultDelay, "직접 정함");
            s.UseDefaultDelay = true;
            T.Eq(null, s.DelayMs, "기본으로 돌림");
            s.UseDefaultDelay = false;
            T.Eq(1500, s.DelayMs, "마지막 값 기억");
            s.WheelNotches = 0;
            T.Eq(-1, s.WheelNotches, "휠 0칸은 아래 1칸으로");
        }

        private static void ChangeNotifications()
        {
            var settings = new AppSettings();
            var m = new Macro { Name = "가" };
            settings.Macros.Add(m);
            int changes = 0;
            settings.Changed += (s, e) => changes++;

            var step = new MacroStep();
            m.Steps.Add(step);
            T.True(changes >= 1, "단계 추가는 저장");
            T.Eq(1, step.Number, "순번");

            changes = 0;
            step.X = 77;
            T.True(changes >= 1, "단계 값 바꿈은 저장");

            changes = 0;
            m.State = RunState.Running;
            m.DoneCount = 5;
            m.LastResult = "멈춤";
            m.HotkeyProblem = "겹침";
            T.Eq(0, changes, "실행 상태는 저장하지 않음");

            changes = 0;
            m.Steps.Insert(0, new MacroStep());
            T.Eq(2, step.Number, "앞에 끼우면 순번이 밀림");

            changes = 0;
            settings.Macros.Remove(m);
            m.Name = "나";
            T.Eq(1, changes, "지운 매크로는 더 알리지 않음(지울 때 한 번만)");
        }

        // ---------------- JSON·설정 ----------------

        private static void JsonRoundTrip()
        {
            var root = new Dictionary<string, object>
            {
                ["한글"] = "값 \"따옴표\" \\ 역슬래시\n줄바꿈\t탭 \u2028",
                ["숫자"] = 1.5,
                ["정수"] = 42,
                ["음수"] = -7,
                ["참"] = true,
                ["없음"] = null,
                ["배열"] = new List<object> { 1, "둘", new Dictionary<string, object> { ["셋"] = 3 } },
                ["빈 객체"] = new Dictionary<string, object>(),
                ["이모지"] = "😀",
            };
            string text = Json.Write(root);
            var back = (Dictionary<string, object>)Json.Parse(text);
            T.Eq((string)root["한글"], (string)back["한글"], "문자열");
            T.Eq(1.5, (double)back["숫자"], "실수");
            T.Eq(42.0, (double)back["정수"], "정수");
            T.Eq(-7.0, (double)back["음수"], "음수");
            T.Eq(true, (bool)back["참"], "참");
            T.True(back["없음"] == null, "null");
            var arr = (List<object>)back["배열"];
            T.Eq(3, arr.Count, "배열 길이");
            T.Eq(3.0, (double)((Dictionary<string, object>)arr[2])["셋"], "겹친 객체");
            T.Eq("😀", (string)back["이모지"], "서로게이트");
            T.Eq(text, Json.Write(back), "다시 쓰면 같은 글(정수는 실수로 읽혀도 같은 모양)");
            T.Eq("A", (string)Json.Parse("\"\\u0041\""), "\\u 이스케이프");
            T.Eq("x", (string)((Dictionary<string, object>)Json.Parse("\uFEFF{\"a\":\"x\"}"))["a"], "BOM");
        }

        private static void JsonErrors()
        {
            foreach (var bad in new[] { "", "{", "{\"a\":}", "[1,]", "{\"a\" 1}", "\"abc", "tru", "{} x", "{\"a\":1,}", "[\"\\q\"]" })
                T.Throws<FormatException>(() => Json.Parse(bad), "깨진 글 " + bad);
        }

        private static AppSettings Sample()
        {
            var s = new AppSettings
            {
                Topmost = true,
                MinimizeToTray = false,
                ShowToasts = false,
                StopAllHotkey = new KeyCombo(KeyMods.Ctrl | KeyMods.Alt, 0x53),
                RecordHotkey = new KeyCombo(KeyMods.None, 0x78),
                StartDelaySec = 5,
                UpdateCheck = false,
                LastUpdateCheckUtc = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc),
            };
            s.WindowLeft = 120.5;
            s.WindowTop = 80;
            s.WindowWidth = 1111;
            s.WindowHeight = 777;
            s.WindowMaximized = true;
            var m = new Macro { Name = "로그인 반복", Hotkey = new KeyCombo(KeyMods.Ctrl, 0x31), IntervalMs = 250, Repeat = RepeatMode.Count, RepeatCount = 42, Enabled = false };
            m.Steps.Add(new MacroStep { Kind = StepKind.Click, Button = ClickButton.Right, ClickCount = 3, Position = PositionMode.Fixed, X = -100, Y = 2000, ReturnCursor = true, HoldMs = 30, DelayMs = 900 });
            m.Steps.Add(new MacroStep { Kind = StepKind.Move, Position = PositionMode.StartPoint });
            m.Steps.Add(new MacroStep { Kind = StepKind.Key, Key = new KeyCombo(KeyMods.Ctrl | KeyMods.Shift, 0x45), HoldMs = 10 });
            m.Steps.Add(new MacroStep { Kind = StepKind.Text, Text = "아이디\n비밀번호\t\"끝\"" });
            m.Steps.Add(new MacroStep { Kind = StepKind.Wheel, WheelNotches = 7, Position = PositionMode.Fixed, X = 3, Y = 4 });
            s.Macros.Add(m);
            s.Macros.Add(new Macro { Name = "두 번째" });
            s.SelectedIndex = 1;
            return s;
        }

        private static void SettingsRoundTrip()
        {
            var s = Sample();
            string json = SettingsSerializer.ToJson(s);
            var back = SettingsSerializer.FromJson(json);
            T.Eq(json, SettingsSerializer.ToJson(back), "다시 쓴 JSON이 같음");
            T.Eq(2, back.Macros.Count, "매크로 수");
            var m = back.Macros[0];
            T.Eq(5, m.Steps.Count, "단계 수");
            T.Eq(StepKind.Wheel, m.Steps[4].Kind, "마지막 단계 종류");
            T.Eq(7, m.Steps[4].WheelNotches, "휠 칸");
            T.Eq(900, m.Steps[0].DelayMs, "단계 대기");
            T.Eq(null, m.Steps[1].DelayMs, "기본 간격");
            T.Eq(PositionMode.StartPoint, m.Steps[1].Position, "이동 위치");
            T.Eq("아이디\n비밀번호\t\"끝\"", m.Steps[3].Text, "글자");
            T.Eq(false, m.Enabled, "꺼 둠");
            T.Eq(1, back.SelectedIndex, "고른 매크로");
            T.True(json.Contains("\"repeat\": \"count\""), "열거형은 이름 글자로");
            T.True(json.Contains("\"kind\": \"wheel\""), "단계 종류 이름");
        }

        private static void SettingsDefaults()
        {
            var s = SettingsSerializer.FromJson("{\"macros\":[{\"name\":\"가\",\"steps\":[{\"kind\":\"key\"},{\"kind\":\"moveX\"},{}],\"future\":1}],\"newThing\":[1,2]}");
            var d = new AppSettings();
            T.Eq(d.MinimizeToTray, s.MinimizeToTray, "트레이 기본");
            T.Eq(d.StopAllHotkey, s.StopAllHotkey, "모두 멈춤 기본(Pause)");
            T.Eq(d.RecordHotkey, s.RecordHotkey, "기록 기본(F8)");
            T.Eq(1, s.Macros.Count, "매크로");
            var m = s.Macros[0];
            T.Eq(100, m.IntervalMs, "간격 기본");
            T.Eq(3, m.Steps.Count, "단계 3개");
            T.Eq(StepKind.Key, m.Steps[0].Kind, "key");
            T.Eq(StepKind.Click, m.Steps[1].Kind, "모르는 종류는 클릭으로");
            T.Eq(StepKind.Click, m.Steps[2].Kind, "빈 단계도 클릭으로");
            var clamp = SettingsSerializer.FromJson("{\"macros\":[{\"intervalMs\":0,\"repeatCount\":-5,\"steps\":[{\"holdMs\":999999,\"clicks\":9,\"delayMs\":0}]}],\"startDelaySec\":99}");
            T.Eq(1, clamp.Macros[0].IntervalMs, "간격 최소 1");
            T.Eq(1, clamp.Macros[0].RepeatCount, "횟수 최소 1");
            T.Eq(MacroStep.MaxHoldMs, clamp.Macros[0].Steps[0].HoldMs, "누름 최대");
            T.Eq(3, clamp.Macros[0].Steps[0].ClickCount, "클릭 최대 3");
            T.Eq(1, clamp.Macros[0].Steps[0].DelayMs, "대기 최소 1");
            T.Eq(10, clamp.StartDelaySec, "시작 지연 최대 10");
            var emptyHotkey = SettingsSerializer.FromJson("{\"stopAllHotkey\":\"\"}");
            T.Eq(KeyCombo.None, emptyHotkey.StopAllHotkey, "비운 모두 멈춤은 비운 채로");
            T.Throws<FormatException>(() => SettingsSerializer.FromJson("[1,2]"), "배열은 거절");
        }

        /// <summary>시험 폴더를 지우고, 비었으면 시험 전용 위 폴더(%TEMP%\HotMacroTests)도 지운다. 다른 시험이 쓰는 중이면 그대로 둔다.</summary>
        private static void DeleteTestDir(string dir)
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
            try { Directory.Delete(Path.GetDirectoryName(dir)); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        private static void SettingsStoreFiles()
        {
            string dir = Path.Combine(Path.GetTempPath(), "HotMacroTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string path = Path.Combine(dir, "settings.json");
                var store = new SettingsStore(path);

                var fresh = store.Load(out string notice);
                T.True(notice == null, "처음엔 알림 없음");
                T.Eq(1, fresh.Macros.Count, "처음엔 기본 매크로 하나");
                T.Eq(new KeyCombo(KeyMods.None, 0x75), fresh.Macros[0].Hotkey, "기본 매크로 F6");

                var s1 = Sample();
                store.Save(s1);
                T.True(File.Exists(path) && !File.Exists(store.BackupPath), "첫 저장은 .bak 없음");
                s1.Macros[0].Name = "바뀐 이름";
                store.Save(s1);
                T.True(File.Exists(store.BackupPath), "둘째 저장부터 .bak");
                T.True(File.ReadAllText(store.BackupPath).Contains("로그인 반복"), ".bak은 바로 전 내용");
                T.True(!File.Exists(path + ".tmp"), "임시 파일 남지 않음");
                T.True(!File.ReadAllBytes(path).Take(3).SequenceEqual(new byte[] { 0xEF, 0xBB, 0xBF }), "BOM 없는 UTF-8");

                File.WriteAllText(path, "{ 깨진 파일");
                var recovered = store.Load(out notice);
                T.True(notice != null && notice.Contains("바로 전 저장본"), "깨지면 .bak을 읽고 알림: " + notice);
                T.Eq("로그인 반복", recovered.Macros[0].Name, ".bak 내용");
                T.True(Directory.GetFiles(dir, "settings.broken-*.json").Length == 1, "깨진 파일 보관");
                byte[] odd = { 0xEF, 0xBB, 0xBF, (byte)'{', 0xFF, 0xFE, (byte)'x' };
                File.WriteAllBytes(path, odd);
                store.Load(out notice);
                T.True(Directory.GetFiles(dir, "settings.broken-*.json").Any(f => File.ReadAllBytes(f).SequenceEqual(odd)), "깨진 원본은 바이트 그대로 보관(BOM·잘못된 UTF-8 포함)");

                File.WriteAllText(path, "{ 또 깨짐");
                File.WriteAllText(store.BackupPath, "도 깨짐");
                var defaults = store.Load(out notice);
                T.True(notice != null && notice.Contains("기본 설정"), "둘 다 깨지면 기본: " + notice);
                T.Eq(1, defaults.Macros.Count, "기본 설정");

                string portableDir = Path.Combine(dir, "portable");
                Directory.CreateDirectory(portableDir);
                T.True(!SettingsStore.CreateDefault(portableDir).IsPortable, "파일 없으면 AppData");
                File.WriteAllText(Path.Combine(portableDir, SettingsStore.PortableFileName), "{}");
                var p = SettingsStore.CreateDefault(portableDir);
                T.True(p.IsPortable && p.FilePath.StartsWith(portableDir), "exe 옆 파일이면 휴대 모드");
                T.Eq(0, p.Load(out notice).Macros.Count, "빈 객체 설정은 매크로 0개");
            }
            finally { DeleteTestDir(dir); }
        }

        private static void SettingsNewerVersion()
        {
            string dir = Path.Combine(Path.GetTempPath(), "HotMacroTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string path = Path.Combine(dir, "settings.json");
                File.WriteAllText(path, "{\"version\": 99, \"macros\": [{\"name\": \"새 판\", \"futureField\": 1}]}");
                var s = new SettingsStore(path).Load(out string notice);
                T.True(notice != null && notice.Contains("더 새 판"), "알림: " + notice);
                T.Eq("새 판", s.Macros[0].Name, "읽을 수 있는 값은 읽음");
                T.Eq(1, Directory.GetFiles(dir, "settings.newer-*.json").Length, "원본 보관");
            }
            finally { DeleteTestDir(dir); }
        }

        // ---------------- 실행기 ----------------

        private static Macro OneStep(MacroStep step, int intervalMs = 10, RepeatMode repeat = RepeatMode.Count, int count = 1)
        {
            var m = new Macro { Name = "시험", IntervalMs = intervalMs, Repeat = repeat, RepeatCount = count };
            m.Steps.Add(step);
            return m;
        }

        private static MacroRun RunToEnd(Macro m, FakeSink sink, bool waitMods = false, int timeoutMs = 5000)
        {
            var run = new MacroRun(m, sink, waitMods);
            run.Start();
            T.True(run.WaitForExit(timeoutMs), "제때 끝나야 함");
            return run;
        }

        private static void RunClickCount()
        {
            var sink = new FakeSink();
            var run = RunToEnd(OneStep(new MacroStep(), 10, RepeatMode.Count, 5), sink);
            T.Eq(RunEnd.Completed, run.EndReason, "끝 까닭");
            T.Eq(5L, run.Passes, "반복 수");
            T.Eq(5, sink.Sent.Count, "묶음 수");
            T.True(sink.Batches().All(b => b == "down(Left) up(Left)"), "현재 위치 클릭은 이동 없이: " + sink.All());
            // 실행기는 시작 시각 기준 절대 일정(0·10·20·30·40ms)으로 돈다. 첫 클릭은 처음 실행의 준비 시간만큼 늦을 수 있어
            // 둘째~다섯째 클릭 사이(30ms)를 잰다.
            var t = sink.Times();
            double span = t[4] - t[1];
            T.True(span >= 29.5 && span < 36, $"둘째~다섯째 클릭 30ms 근처여야 함: {span:F1}ms");
            for (int i = 2; i < 5; i++)
                T.True(t[i] - t[i - 1] >= 9 && t[i] - t[i - 1] < 13, $"{i}번째 간격 10ms 근처: {t[i] - t[i - 1]:F1}ms");
        }

        private static void RunFixedDoubleReturn()
        {
            var sink = new FakeSink { CursorX = 7, CursorY = 8 };
            RunToEnd(OneStep(new MacroStep { ClickCount = 2, Position = PositionMode.Fixed, X = 100, Y = 200, ReturnCursor = true }), sink);
            T.Eq("move(100,200) down(Left) up(Left) down(Left) up(Left) move(7,8)", sink.Batches().Single(), "한 묶음");
        }

        private static void RunStartPoint()
        {
            var sink = new FakeSink { CursorX = 50, CursorY = 60 };
            var m = OneStep(new MacroStep { Position = PositionMode.StartPoint }, 15, RepeatMode.Count, 3);
            var run = new MacroRun(m, sink, false);
            run.Start();
            Thread.Sleep(5);
            lock (sink) { sink.CursorX = 300; sink.CursorY = 300; } // 사용자가 마우스를 옮김
            T.True(run.WaitForExit(3000), "끝남");
            T.True(sink.Batches().All(b => b.StartsWith("move(50,60) ")), "늘 시작 자리에서: " + sink.All());
        }

        private static void RunKeyCombo()
        {
            var sink = new FakeSink();
            RunToEnd(OneStep(new MacroStep { Kind = StepKind.Key, Key = new KeyCombo(KeyMods.Ctrl, 0x43) }), sink);
            T.Eq("kd(0x11) kd(0x43) ku(0x43) ku(0x11)", sink.Batches().Single());
            var sink2 = new FakeSink();
            RunToEnd(OneStep(new MacroStep { Kind = StepKind.Key, Key = new KeyCombo(KeyMods.Ctrl | KeyMods.Alt | KeyMods.Shift, 0x44) }), sink2);
            T.Eq("kd(0x11) kd(0x12) kd(0x10) kd(0x44) ku(0x44) ku(0x10) ku(0x12) ku(0x11)", sink2.Batches().Single());
            var sink3 = new FakeSink();
            RunToEnd(OneStep(new MacroStep { Kind = StepKind.Key }), sink3);
            T.Eq(0, sink3.Sent.Count, "키를 안 정했으면 보내지 않음");
        }

        private static void RunText()
        {
            var sink = new FakeSink();
            RunToEnd(OneStep(new MacroStep { Kind = StepKind.Text, Text = "가\r\n나\t😀" }), sink);
            T.Eq("char(가) char(가) kd(0x0D) ku(0x0D) char(나) char(나) kd(0x09) ku(0x09) char(\ud83d) char(\ud83d) char(\ude00) char(\ude00)",
                sink.Batches().Single());
            var longText = new string('a', 70);
            var sink2 = new FakeSink();
            RunToEnd(OneStep(new MacroStep { Kind = StepKind.Text, Text = longText }), sink2);
            T.Eq(3, sink2.Sent.Count, "32글자씩 나눠 보냄");
            T.Eq(140, sink2.Sent.Sum(s => s.batch.Count), "글자마다 누름·뗌");
        }

        private static void RunWheel()
        {
            var sink = new FakeSink { CursorX = 1, CursorY = 2 };
            RunToEnd(OneStep(new MacroStep { Kind = StepKind.Wheel, WheelNotches = 3, Position = PositionMode.Fixed, X = 30, Y = 40, ReturnCursor = true }), sink);
            T.Eq("move(30,40) wheel(3) move(1,2)", sink.Batches().Single());
        }

        private static void RunHoldCancel()
        {
            var sink = new FakeSink();
            var m = OneStep(new MacroStep { HoldMs = 2000 });
            var run = new MacroRun(m, sink, false);
            run.Start();
            Thread.Sleep(50);
            run.Stop();
            T.True(run.WaitForExit(1000), "누름 중에도 바로 멈춤");
            T.Eq(RunEnd.Stopped, run.EndReason, "끝 까닭");
            T.Eq("down(Left) | up(Left)", sink.All(), "뗌을 보냄");

            var sink2 = new FakeSink();
            var k = OneStep(new MacroStep { Kind = StepKind.Key, Key = new KeyCombo(KeyMods.Shift, 0x57), HoldMs = 2000 });
            var run2 = new MacroRun(k, sink2, false);
            run2.Start();
            Thread.Sleep(50);
            run2.Stop();
            T.True(run2.WaitForExit(1000), "키 누름 중 멈춤");
            T.Eq("kd(0x10) kd(0x57) | ku(0x57) ku(0x10)", sink2.All(), "키도 뗌");

            var sink3 = new FakeSink { CursorX = 5, CursorY = 5 };
            var sw = Stopwatch.StartNew();
            RunToEnd(OneStep(new MacroStep { HoldMs = 40, Position = PositionMode.Fixed, X = 9, Y = 9, ReturnCursor = true }), sink3);
            T.Eq("move(9,9) down(Left) | up(Left) move(5,5)", sink3.All(), "누름: 내림·올림+되돌리기");
            var t = sink3.Times();
            T.True(t[1] - t[0] >= 39, $"40ms 누름: {t[1] - t[0]:F1}ms");
        }

        private static void RunOwnWindowSkip()
        {
            var sink = new FakeSink { OwnWindowAt = (x, y) => true, OwnForeground = true };
            var m = new Macro { Name = "자기 창", IntervalMs = 1, Repeat = RepeatMode.Count, RepeatCount = 3 };
            m.Steps.Add(new MacroStep());
            m.Steps.Add(new MacroStep { Kind = StepKind.Key, Key = new KeyCombo(KeyMods.None, 0x41) });
            m.Steps.Add(new MacroStep { Kind = StepKind.Text, Text = "abc" });
            m.Steps.Add(new MacroStep { Kind = StepKind.Move, Position = PositionMode.Fixed, X = 1, Y = 1 });
            var run = RunToEnd(m, sink);
            T.Eq(9, run.SkippedOwnWindow, "클릭·키·글자 3종 × 3번 건너뜀");
            T.True(sink.Batches().All(b => b == "move(1,1)"), "이동만 보냄: " + sink.All());
        }

        private static void RunSendError()
        {
            var sink = new FakeSink { FailOnSendNumber = 3 };
            var run = RunToEnd(OneStep(new MacroStep(), 1, RepeatMode.UntilStopped), sink);
            T.Eq(RunEnd.Error, run.EndReason, "오류로 끝남");
            T.Eq("가짜 실패", run.ErrorMessage, "까닭");
            T.Eq(2, sink.Sent.Count, "두 번 보내고 멈춤");
        }

        private static void SettingsPartialProblems()
        {
            string dir = Path.Combine(Path.GetTempPath(), "HotMacroTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var store = new SettingsStore(Path.Combine(dir, "settings.json"));
                File.WriteAllText(store.FilePath,
                    "{\"version\":1,\"stopAllHotkey\":\"Pause\",\"macros\":[{\"name\":\"A\",\"hotkey\":\"Hyper+F1\",\"intervalMs\":\"빠르게\"," +
                    "\"steps\":[{\"kind\":\"Jump\"},{\"kind\":\"Click\",\"clicks\":2},5]},\"x\"]}");
                var s = store.Load(out string notice);
                T.Eq(1, s.Macros.Count, "객체인 매크로만");
                var m = s.Macros[0];
                T.True(m.Hotkey.IsEmpty, "알 수 없는 단축키는 없음으로");
                T.Eq(2, m.Steps.Count, "객체인 단계만");
                T.Eq(StepKind.Click, m.Steps[0].Kind, "모르는 종류는 클릭으로");
                T.True(notice != null && notice.Contains("5개") && notice.Contains("hotkey=") && notice.Contains("partial"), "알림: " + notice);
                T.True(Directory.GetFiles(dir, "settings.partial-*.json").Length == 1, "원본 사본을 남김");
                store.Load(out string again);
                T.True(again != null && Directory.GetFiles(dir, "settings.partial-*.json").Length == 1, "고치지 않고 다시 읽어도 같은 사본을 또 만들지 않음");

                // 정상 파일은 알림이 없다(없는 값·null은 문제가 아님)
                File.WriteAllText(store.FilePath, SettingsSerializer.ToJson(SettingsFor()));
                store.Load(out string notice2);
                T.True(notice2 == null, "정상 파일은 알림 없음: " + notice2);
                File.WriteAllText(store.FilePath, "{\"version\":1,\"macros\":[{\"name\":\"B\",\"steps\":[{\"kind\":\"Click\",\"delayMs\":null}]}]}");
                store.Load(out string notice3);
                T.True(notice3 == null, "빠진 값·null은 문제 아님: " + notice3);
            }
            finally { DeleteTestDir(dir); }
        }

        private static AppSettings SettingsFor()
        {
            var s = AppSettings.CreateDefault();
            s.Macros[0].Steps.Add(new MacroStep { Kind = StepKind.Key, Key = new KeyCombo(KeyMods.Ctrl, 0x43) });
            s.Macros[0].Steps.Add(new MacroStep { Kind = StepKind.Text, Text = "가😀" });
            return s;
        }

        private static void TextLimitKeepsSurrogates()
        {
            T.Eq("abc", TextCut.Head("abc\uD83D", 100), "한도 안이어도 끝의 낱 앞 반쪽은 뗌(글 칸이 쌍 가운데서 자른 경우)");
            T.Eq("abc", new MacroStep { Kind = StepKind.Text, Text = "abc\uD83D" }.Text, "글자 동작도 같음");
            var st = new MacroStep { Kind = StepKind.Text, Text = new string('a', MacroStep.MaxTextLength - 1) + "😀" };
            T.Eq(MacroStep.MaxTextLength - 1, st.Text.Length, "쌍이 한도에 걸치면 둘 다 뺌");
            T.True(!char.IsHighSurrogate(st.Text[st.Text.Length - 1]), "반쪽 이모지가 남지 않음");
            st.Text = new string('b', MacroStep.MaxTextLength - 2) + "😀";
            T.Eq(MacroStep.MaxTextLength, st.Text.Length, "한도 안이면 그대로");
            T.Eq("ab…", TextCut.Head("ab😀", 3) + "…", "요약 자르기도 쌍을 가르지 않음");
        }

        private static void MacroListChanges()
        {
            var a = new Macro { Name = "가" };
            var b = new Macro { Name = "나" };
            var c = new Macro { Name = "다" };
            var list = new System.Collections.ObjectModel.ObservableCollection<Macro> { a, b, c };
            var removed = new List<string>();
            var added = new List<string>();
            list.CollectionChanged += (s, e) =>
            {
                removed.AddRange(Views.MainWindow.RemovedMacros(e).Select(m => m.Name));
                added.AddRange(Views.MainWindow.AddedMacros(e).Select(m => m.Name));
            };

            list.Move(2, 0); // ▲를 두 번 누른 것과 같은 한 칸 넘는 이동도 Move 하나
            T.Eq("", string.Join(",", removed) + string.Join(",", added), "순서 바꾸기는 빠지거나 든 것 없음");

            list.Remove(b);
            T.Eq("나", string.Join(",", removed), "지우기");
            list.Add(new Macro { Name = "라" });
            T.Eq("라", string.Join(",", added), "더하기");
            removed.Clear(); added.Clear();
            list[0] = new Macro { Name = "마" };
            T.Eq("다", string.Join(",", removed), "바꿔 끼우면 옛것은 빠짐");
            T.Eq("마", string.Join(",", added), "새것은 듦");
        }

        private static void WindowPlaceOnScreen()
        {
            var work = System.Windows.SystemParameters.WorkArea;
            System.Windows.Window Open(double left, double top, bool maximize)
            {
                var w = new System.Windows.Window
                {
                    Width = 400, Height = 300, ShowInTaskbar = false,
                    WindowStartupLocation = System.Windows.WindowStartupLocation.Manual, Left = left, Top = top,
                };
                w.SourceInitialized += (s, e) => Views.MainWindow.PlaceOnScreen(w, maximize, Win32InputSink.OnAnyMonitor);
                w.Show();
                return w;
            }
            bool InWork(System.Windows.Rect r) => r.Left >= work.Left && r.Top >= work.Top && r.Left < work.Right && r.Top < work.Bottom;

            var a = Open(30000, 30000, true); // 어느 모니터에도 없는 자리 + 최대화
            try
            {
                T.Eq(System.Windows.WindowState.Maximized, a.WindowState, "최대화로 뜸");
                T.True(InWork(a.RestoreBounds), "복원 위치를 작업 영역 안으로 옮김: " + a.RestoreBounds);
                a.WindowState = System.Windows.WindowState.Normal;
                T.True(InWork(new System.Windows.Rect(a.Left, a.Top, a.Width, a.Height)), $"복원하면 보이는 자리: {a.Left},{a.Top}");
            }
            finally { a.Close(); }

            var b = Open(work.Left + 20, work.Top + 30, false); // 보이는 자리는 그대로
            try
            {
                T.Eq(System.Windows.WindowState.Normal, b.WindowState, "보통");
                T.True(Math.Abs(b.Left - (work.Left + 20)) < 1 && Math.Abs(b.Top - (work.Top + 30)) < 1, $"옮기지 않음: {b.Left},{b.Top}");
            }
            finally { b.Close(); }
        }

        private static void SettingsLockedFile()
        {
            string dir = Path.Combine(Path.GetTempPath(), "HotMacroTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var store = new SettingsStore(Path.Combine(dir, "settings.json"));
                string original = SettingsSerializer.ToJson(SettingsFor());
                File.WriteAllText(store.FilePath, original);

                // 잠깐(약 0.15초) 잠긴 파일은 기다렸다 다시 읽는다
                var brief = new FileStream(store.FilePath, FileMode.Open, FileAccess.Read, FileShare.None);
                var release = new Thread(() => { Thread.Sleep(150); brief.Dispose(); });
                release.Start();
                var s = store.Load(out string notice);
                release.Join();
                T.True(notice == null && s.Macros.Count == 1 && !store.ProtectingOriginal, "다시 읽어 정상으로: " + notice);

                // 끝내 못 읽고 사본도 못 남기면 이번 실행에서는 덮어쓰지 않는다
                var store2 = new SettingsStore(store.FilePath);
                using (new FileStream(store.FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    store2.Load(out string notice2);
                    T.True(store2.ProtectingOriginal && notice2 != null && notice2.Contains("저장하지 않습니다"), "원본을 지킴: " + notice2);
                    T.Throws<IOException>(() => store2.Save(AppSettings.CreateDefault()), "저장을 막음");
                }
                T.Eq(original, File.ReadAllText(store.FilePath), "원본 그대로");
                T.True(Directory.GetFiles(dir, "settings.broken-*.json").Length == 0, "남겼다고 하지 않은 사본이 없음");

                // 같은 길이의 옛 사본 하나가 잠겨 있어도 새 사본은 남긴다(원본 보호로 빠지지 않음)
                File.WriteAllText(store.FilePath, "{ broken!");
                string oldCopy = Path.Combine(dir, "settings.broken-20000101-000000.json");
                File.WriteAllText(oldCopy, "{ BROKEN!");
                using (new FileStream(oldCopy, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    var store3 = new SettingsStore(store.FilePath);
                    store3.Load(out string notice3);
                    T.True(!store3.ProtectingOriginal && notice3 != null && notice3.Contains("남겼습니다"), "옛 사본이 잠겨도 새 사본: " + notice3);
                }
            }
            finally { DeleteTestDir(dir); }
        }

        private static void SingleInstanceHandshake()
        {
            using (var first = SingleInstance.Acquire(0))
            {
                T.True(first.IsFirst, "첫 실행");
                int woke = 0;
                first.ListenForActivation(() => { Interlocked.Increment(ref woke); first.AcknowledgeActivation(); });
                // 뮤텍스는 같은 스레드에서 다시 잡히므로 두 번째 실행은 다른 스레드에서 흉내 낸다
                bool signaled = false, isFirst = true;
                long ms = 0;
                var t = new Thread(() =>
                {
                    using (var second = SingleInstance.Acquire(0))
                    {
                        isFirst = second.IsFirst;
                        var sw = Stopwatch.StartNew();
                        signaled = second.SignalFirstInstance();
                        ms = sw.ElapsedMilliseconds;
                    }
                });
                t.Start();
                T.True(t.Join(5000), "두 번째 실행이 끝남");
                T.True(!isFirst, "두 번째는 첫 실행이 아님");
                T.True(signaled && Volatile.Read(ref woke) == 1, "앞 실행을 깨움");
                T.True(ms < 1500, $"알림을 받아 곧 끝남({ms}ms, 알림이 없으면 2초 기다림)");
            }
        }

        private static void PartialSendRelease()
        {
            string Ups(InputBatch b, int sent) => Win32InputSink.StillPressed(b, sent).ToString();
            var combo = new InputBatch().KeyDown(0x11).KeyDown(0x43).KeyUp(0x43).KeyUp(0x11); // Ctrl+C
            T.Eq("ku(0x11)", Ups(combo, 1), "Ctrl만 들어감");
            T.Eq("ku(0x43) ku(0x11)", Ups(combo, 2), "C까지 들어감: 나중에 누른 것부터");
            T.Eq("ku(0x11)", Ups(combo, 3), "C는 이미 뗌");
            T.Eq("", Ups(combo, 4), "모두 들어감");
            T.Eq("", Ups(combo, 0), "아무것도 안 들어감: 들어가지 않은 뒷부분은 떼지 않음");
            var click = new InputBatch().MoveTo(10, 20).ButtonDown(ClickButton.Left).ButtonUp(ClickButton.Left).MoveTo(1, 2);
            T.Eq("up(Left)", Ups(click, 2), "누른 채 끊긴 클릭");
            T.Eq("", Ups(click, 3), "뗀 뒤 끊김");
            var text = new InputBatch().Char('가').Char('나');
            T.Eq("char(가)", Ups(text, 1), "글자 누름만 들어감");
            T.Eq("char(나)", Ups(text, 3), "둘째 글자 누름까지");
            T.True(Win32InputSink.StillPressed(text, 1).Actions[0].B == 1, "글자는 뗌(B=1)으로 보낸다");
        }

        private static void RunOffScreenSkip()
        {
            var sink = new FakeSink { OnScreen = (x, y) => x < 1920 };
            var m = OneStep(new MacroStep { Position = PositionMode.Fixed, X = 3000, Y = 10 }, 5, RepeatMode.Count, 3);
            m.Steps.Add(new MacroStep { Kind = StepKind.Wheel, Position = PositionMode.Fixed, X = 3000, Y = 10 });
            m.Steps.Add(new MacroStep { Kind = StepKind.Move, Position = PositionMode.Fixed, X = 3000, Y = 10 });
            m.Steps.Add(new MacroStep { Position = PositionMode.Fixed, X = 100, Y = 10 });
            var run = RunToEnd(m, sink);
            T.Eq(RunEnd.Completed, run.EndReason, "끝 까닭");
            T.Eq(9, run.SkippedOffScreen, "화면 밖 클릭·휠·이동 3번씩");
            T.Eq("move(100,10) down(Left) up(Left) | move(100,10) down(Left) up(Left) | move(100,10) down(Left) up(Left)", sink.All(), "화면 안 클릭만 보냄");

            // 시작 자리 고정도 같고(실행 중 그 모니터가 빠진 경우), 화면 밖이면 자기 창 검사까지 가지 않는다
            var sink2 = new FakeSink { CursorX = 3000, CursorY = 10, OnScreen = (x, y) => x < 1920, OwnWindowAt = (x, y) => true };
            var run2 = RunToEnd(OneStep(new MacroStep { Position = PositionMode.StartPoint }, 5, RepeatMode.Count, 2), sink2);
            T.Eq(2, run2.SkippedOffScreen, "시작 자리가 화면 밖");
            T.Eq(0, run2.SkippedOwnWindow, "자기 창으로 세지 않음");
            T.Eq("", sink2.All(), "보낸 것 없음");
        }

        private static void RunEmpty()
        {
            var run = RunToEnd(new Macro { Name = "빈" }, new FakeSink());
            T.Eq(RunEnd.Error, run.EndReason);
            T.True(run.ErrorMessage.Contains("동작이 없습니다"), run.ErrorMessage);
            var noCursor = RunToEnd(OneStep(new MacroStep { Position = PositionMode.StartPoint }), new FakeSink { CursorReadable = false });
            T.Eq(RunEnd.Error, noCursor.EndReason, "커서를 못 읽으면 오류");
        }

        private static void RunWaitModifiers()
        {
            var clock = Stopwatch.StartNew();
            var sink = new FakeSink { ModifiersDown = () => clock.ElapsedMilliseconds < 120 };
            sink.Clock.Restart();
            clock.Restart();
            RunToEnd(OneStep(new MacroStep()), sink, waitMods: true);
            T.True(sink.Times()[0] >= 115, $"수식키를 뗀 뒤 시작: {sink.Times()[0]:F0}ms");

            var stuck = new FakeSink { ModifiersDown = () => true };
            var sw = Stopwatch.StartNew();
            RunToEnd(OneStep(new MacroStep()), stuck, waitMods: true);
            T.True(sw.ElapsedMilliseconds >= 1900 && sw.ElapsedMilliseconds < 3000, $"계속 눌려 있으면 2초 뒤 그냥 시작: {sw.ElapsedMilliseconds}ms");
        }

        private static void RunPerStepDelay()
        {
            var sink = new FakeSink();
            var m = new Macro { Name = "대기", IntervalMs = 10, Repeat = RepeatMode.Count, RepeatCount = 3 };
            m.Steps.Add(new MacroStep { DelayMs = 50 });
            m.Steps.Add(new MacroStep());
            RunToEnd(m, sink);
            var t = sink.Times();
            T.Eq(6, t.Count, "6번");
            double[] expect = { 0, 50, 60, 110, 120, 170 };
            for (int i = 1; i < 6; i++)
            {
                double got = t[i] - t[0];
                T.True(Math.Abs(got - expect[i]) < 6, $"{i}번째 {expect[i]}ms 근처여야 함: {got:F1}");
            }
        }

        private static void RunNoDrift()
        {
            var sink = new FakeSink();
            RunToEnd(OneStep(new MacroStep(), 1, RepeatMode.Count, 1000), sink, timeoutMs: 10000);
            var t = sink.Times();
            double total = t.Last() - t.First();
            T.True(Math.Abs(total - 999) < 2.0, $"첫~마지막 999ms 근처여야 함: {total:F2}ms");
        }

        private static void RunGateNoBurst()
        {
            var sink = new FakeSink();
            var b = OneStep(new MacroStep(), 20, RepeatMode.Count, 8);
            var a = OneStep(new MacroStep { HoldMs = 150 }); // 마우스 누르고 있기는 끌기가 되지 않게 문을 쥔다
            var rb = new MacroRun(b, sink, false);
            rb.Start();
            Thread.Sleep(25);
            var ra = new MacroRun(a, sink, false);
            ra.Start();
            T.True(ra.WaitForExit(3000) && rb.WaitForExit(3000), "둘 다 끝남");
            List<double> times;
            lock (sink) times = sink.Sent.Where(x => x.batch.ToString() == "down(Left) up(Left)").Select(x => x.ms).ToList();
            T.Eq(8, times.Count, "클릭 8번");
            var gaps = times.Zip(times.Skip(1), (x, y) => y - x).ToList();
            T.True(gaps.Max() >= 100, $"문을 기다린 틈이 있어야 함(최대 틈 {gaps.Max():F0}ms)");
            T.True(gaps.Min() >= 17, $"클릭 사이가 간격(20ms)보다 크게 줄지 않아야 함: 가장 짧은 틈 {gaps.Min():F1}ms · 전체 {string.Join(", ", gaps.Select(g => g.ToString("F0")))}");
        }

        private static void RunKeyHoldDoesNotBlock()
        {
            // 부하에 흔들리지 않게: 누르고 있기를 넉넉히 두고, 눌린 것을 본 뒤에 다른 매크로를 띄운다.
            var sink = new FakeSink();
            var a = OneStep(new MacroStep { Kind = StepKind.Key, Key = new KeyCombo(KeyMods.None, 0x57), HoldMs = 1000 }); // W 누르고 있기
            var b = OneStep(new MacroStep(), 20, RepeatMode.Count, 3);
            var ra = new MacroRun(a, sink, false);
            ra.Start();
            T.True(WaitSent(sink, "kd(0x57)", 3000), "W를 누름");
            var rb = new MacroRun(b, sink, false);
            rb.Start();
            T.True(ra.WaitForExit(5000) && rb.WaitForExit(5000), "둘 다 끝남");
            List<(double ms, string s)> log;
            lock (sink) log = sink.Sent.Select(x => (x.ms, x.batch.ToString())).ToList();
            double down = log.First(x => x.s == "kd(0x57)").ms, up = log.First(x => x.s == "ku(0x57)").ms;
            var clicks = log.Where(x => x.s == "down(Left) up(Left)").Select(x => x.ms).ToList();
            T.Eq(3, clicks.Count, "클릭 3번");
            T.True(clicks.Any(c => c > down && c < up), $"W를 누르고 있는 동안({down:F0}~{up:F0}ms)에도 클릭이 들어감: {string.Join(", ", clicks.Select(c => c.ToString("F0")))}");
            T.True(up - down >= 950, $"누르고 있기 시간은 그대로({up - down:F0}ms)");

            // Shift가 든 누르고 있기는 다른 매크로의 입력에 섞이지 않게 문을 쥔다
            var sink2 = new FakeSink();
            var a2 = OneStep(new MacroStep { Kind = StepKind.Key, Key = new KeyCombo(KeyMods.Shift, 0x57), HoldMs = 300 });
            var b2 = OneStep(new MacroStep(), 20, RepeatMode.Count, 3);
            var ra2 = new MacroRun(a2, sink2, false);
            ra2.Start();
            T.True(WaitSent(sink2, "kd(0x10) kd(0x57)", 3000), "Shift+W를 누름");
            var rb2 = new MacroRun(b2, sink2, false);
            rb2.Start();
            T.True(ra2.WaitForExit(5000) && rb2.WaitForExit(5000), "둘 다 끝남(수식키)");
            List<(double ms, string s)> log2;
            lock (sink2) log2 = sink2.Sent.Select(x => (x.ms, x.batch.ToString())).ToList();
            double up2 = log2.First(x => x.s.StartsWith("ku(0x57)")).ms;
            T.True(log2.Where(x => x.s == "down(Left) up(Left)").All(x => x.ms >= up2), "Shift+W를 뗀 뒤에야 클릭");
        }

        private static bool WaitSent(FakeSink sink, string batch, int timeoutMs)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (sink.HasSent(batch)) return true;
                Thread.Sleep(5);
            }
            return false;
        }

        private static void PumpUntil(Func<bool> done, int timeoutMs)
        {
            var sw = Stopwatch.StartNew();
            while (!done() && sw.ElapsedMilliseconds < timeoutMs)
            {
                var frame = new DispatcherFrame();
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
                Dispatcher.PushFrame(frame);
                Thread.Sleep(10);
            }
        }

        private static void ControllerToggle()
        {
            var sink = new FakeSink();
            var rc = new RunController(() => sink, Dispatcher.CurrentDispatcher, false);
            var m = OneStep(new MacroStep(), 5, RepeatMode.UntilStopped);
            m.Name = "시험";
            rc.ToggleFromHotkey(m);
            T.Eq(RunState.Running, m.State, "켜짐");
            PumpUntil(() => sink.HasSent("down(Left) up(Left)"), 2000);
            rc.ToggleFromHotkey(m);
            PumpUntil(() => m.State == RunState.Idle, 3000);
            T.Eq(RunState.Idle, m.State, "다시 누르면 쉼");
            T.True(!rc.AnyActive, "돌고 있는 것 없음");
            T.True(!string.IsNullOrEmpty(m.LastResult), "결과 글: " + m.LastResult);
        }

        private static void ControllerCountdownStop()
        {
            var sink = new FakeSink();
            var rc = new RunController(() => sink, Dispatcher.CurrentDispatcher, false);
            var m = OneStep(new MacroStep(), 5, RepeatMode.Count, 3);
            rc.ToggleFromWindow(m, 1);
            T.Eq(RunState.CountingDown, m.State, "카운트다운");
            rc.Stop(m);
            T.Eq(RunState.Idle, m.State, "멈춤");
            PumpUntil(() => false, 1300); // 카운트다운이 끝났을 시각을 지나도
            T.Eq(RunState.Idle, m.State, "시작하지 않음");
            T.Eq("", sink.All(), "보낸 것 없음");
        }

        private static void ControllerUnexpectedError()
        {
            var boom = new InvalidOperationException("시험 폭탄");
            var sink = new FakeSink { ThrowOnSend = boom };
            var rc = new RunController(() => sink, Dispatcher.CurrentDispatcher, false);
            var logged = new List<Exception>();
            rc.UnexpectedError += ex => logged.Add(ex);
            var m = OneStep(new MacroStep(), 5, RepeatMode.Count, 2);
            rc.ToggleFromHotkey(m);
            PumpUntil(() => m.State == RunState.Idle, 3000);
            T.True(logged.Count == 1 && ReferenceEquals(logged[0], boom), "예외째 한 번 넘김");
            T.True(m.LastResult != null && m.LastResult.Contains("error.log"), "결과 글이 기록 위치를 알림: " + m.LastResult);

            var sink2 = new FakeSink { FailOnSendNumber = 1 };
            var rc2 = new RunController(() => sink2, Dispatcher.CurrentDispatcher, false);
            var logged2 = new List<Exception>();
            rc2.UnexpectedError += ex => logged2.Add(ex);
            var m2 = OneStep(new MacroStep(), 5, RepeatMode.Count, 2);
            rc2.ToggleFromHotkey(m2);
            PumpUntil(() => m2.State == RunState.Idle, 3000);
            T.Eq(0, logged2.Count, "입력 실패(화면 잠김 등)는 기록하지 않음");
        }

        private static void ControllerOffScreenResult()
        {
            var sink = new FakeSink { OnScreen = (x, y) => false };
            var rc = new RunController(() => sink, Dispatcher.CurrentDispatcher, false);
            var m = OneStep(new MacroStep { Position = PositionMode.Fixed, X = 5000, Y = 5 }, 5, RepeatMode.Count, 2);
            rc.ToggleFromHotkey(m);
            PumpUntil(() => m.State == RunState.Idle, 3000);
            T.True(m.LastResult != null && m.LastResult.Contains("화면 밖 좌표라 2번 건너뜀"), "결과 글: " + m.LastResult);
        }

        private static void RunStartPointReturn()
        {
            var sink = new FakeSink { CursorX = 50, CursorY = 60 };
            var m = OneStep(new MacroStep { Position = PositionMode.StartPoint, ReturnCursor = true }, 250, RepeatMode.Count, 2);
            var run = new MacroRun(m, sink, false);
            run.Start();
            // 첫 클릭이 끝난 것을 본 뒤 옮긴다(잠 시간에 기대면 부하 때 둘째 클릭보다 늦을 수 있다)
            T.True(WaitSent(sink, "move(50,60) down(Left) up(Left) move(50,60)", 2000), "첫 클릭");
            sink.CursorX = 300; sink.CursorY = 300; // 사용자가 마우스를 옮김
            T.True(run.WaitForExit(3000), "끝남");
            var all = sink.Batches();
            T.Eq("move(50,60) down(Left) up(Left) move(50,60)", all[0], "첫 클릭은 그 자리");
            T.Eq("move(50,60) down(Left) up(Left) move(300,300)", all[1], "둘째는 시작 자리를 누르고 지금 커서로 되돌림");
        }

        private static void RunInfiniteStop()
        {
            var sink = new FakeSink();
            var m = OneStep(new MacroStep(), 5, RepeatMode.UntilStopped);
            var run = new MacroRun(m, sink, false);
            run.Start();
            Thread.Sleep(120);
            run.Stop();
            T.True(run.WaitForExit(1000), "멈춤");
            T.Eq(RunEnd.Stopped, run.EndReason);
            T.True(run.Passes >= 15 && run.Passes <= 30, $"5ms 간격 120ms 동안 약 24번: {run.Passes}");
        }

        private static void RunConcurrentGate()
        {
            var sink = new FakeSink { SendDelayMs = 2 };
            var a = OneStep(new MacroStep { Position = PositionMode.Fixed, X = 1, Y = 1 }, 1, RepeatMode.Count, 30);
            var b = OneStep(new MacroStep { Position = PositionMode.Fixed, X = 2, Y = 2 }, 1, RepeatMode.Count, 30);
            var ra = new MacroRun(a, sink, false);
            var rb = new MacroRun(b, sink, false);
            ra.Start();
            rb.Start();
            T.True(ra.WaitForExit(5000) && rb.WaitForExit(5000), "둘 다 끝남");
            T.Eq(60, sink.Sent.Count, "모두 보냄");
            T.Eq(1, sink.MaxConcurrentSends, "한 번에 하나씩만 보냄");
        }

        private static void RunSnapshot()
        {
            var sink = new FakeSink();
            var m = OneStep(new MacroStep(), 20, RepeatMode.Count, 4);
            var run = new MacroRun(m, sink, false);
            run.Start();
            m.Steps[0].Button = ClickButton.Right;
            m.IntervalMs = 1;
            T.True(run.WaitForExit(2000), "끝남");
            T.True(sink.Batches().All(x => x == "down(Left) up(Left)"), "시작할 때 사본으로: " + sink.All());
            var t = sink.Times();
            T.True(t[3] - t[0] >= 55, $"간격도 시작 때 값(20ms): {t[3] - t[0]:F1}");
        }

        // ---------------- 윈도우 경계 ----------------

        private static void AbsoluteMapping()
        {
            // Windows는 정규화 좌표 n을 대략 origin + n*size/65536(버림)으로 되돌린다고 보고 그 가정과 맞는지 본다.
            foreach (int size in new[] { 1024, 1366, 1920, 2560, 3440, 3840, 5760, 7680 })
                foreach (int origin in new[] { 0, -1920, -2560 })
                {
                    for (int x = origin; x < origin + size; x += Math.Max(1, size / 997))
                    {
                        int n = Win32InputSink.ToAbsolute(x, origin, size);
                        T.True(n >= 0 && n <= 65535, "범위");
                        int back = origin + (int)((long)n * size / 65536);
                        if (back != x) throw new Exception($"size {size} origin {origin} x {x} → n {n} → {back}");
                    }
                    int last = Win32InputSink.ToAbsolute(origin + size - 1, origin, size);
                    T.Eq(origin + size - 1, origin + (int)((long)last * size / 65536), "오른쪽 끝 픽셀");
                }
            T.Eq(0, Win32InputSink.ToAbsolute(5, 0, 1), "폭 1");
        }

        private static void Session0SendInput()
        {
            if (Process.GetCurrentProcess().SessionId != 0)
            {
                Console.WriteLine("       (세션 0이 아니라 건너뜀)");
                return;
            }
            try
            {
                new Win32InputSink().Send(new InputBatch().KeyDown(0xE8).KeyUp(0xE8));
                throw new Exception("세션 0에서 보내기가 성공하면 안 됨");
            }
            catch (InputException ex)
            {
                T.Eq(5, ex.Win32Error, "오류 번호(87이면 INPUT 구조체 크기 문제)");
                T.True(ex.Message.Contains("화면이 잠겼"), "사용자에게 보일 까닭");
            }
        }

        private static void WaiterPrecision()
        {
            using (var w = new PreciseWaiter())
            {
                T.True(w.IsHighResolution, "고해상도 대기 타이머(윈도우 10 1803 이상)");
                var errors = new List<double>();
                var ct = CancellationToken.None;
                for (int i = 0; i < 60; i++)
                {
                    long start = PreciseWaiter.Now;
                    long target = PreciseWaiter.AddMs(start, 5);
                    w.WaitUntil(target, ct);
                    errors.Add((PreciseWaiter.Now - target) / PreciseWaiter.TicksPerMs);
                }
                errors.Sort();
                double mean = errors.Average(), p95 = errors[(int)(errors.Count * 0.95)], max = errors.Last();
                Console.WriteLine($"       5ms 대기 60번: 늦음 평균 {mean:F3}ms · 95% {p95:F3}ms · 최대 {max:F3}ms");
                T.True(errors[0] >= 0, "일찍 깨지 않음");
                T.True(mean < 0.5 && p95 < 1.5, "평균 0.5ms·95% 1.5ms 안");

                var cts = new CancellationTokenSource();
                var sw = Stopwatch.StartNew();
                new Thread(() => { Thread.Sleep(30); cts.Cancel(); }).Start();
                bool finished = w.Wait(5000, cts.Token);
                T.True(!finished && sw.ElapsedMilliseconds < 200, $"취소되면 바로 깸: {sw.ElapsedMilliseconds}ms");
            }
        }
    }
}
