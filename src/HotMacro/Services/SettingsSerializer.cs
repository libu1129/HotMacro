using System;
using System.Collections.Generic;
using System.Globalization;
using HotMacro.Model;

namespace HotMacro.Services
{
    /// <summary>AppSettings ↔ JSON 글. 없는 값은 기본값으로, 모르는 값은 무시한다.</summary>
    internal static class SettingsSerializer
    {
        public static string ToJson(AppSettings s)
        {
            var macros = new List<object>();
            foreach (var m in s.Macros) macros.Add(MacroToObj(m));

            var root = new Dictionary<string, object>
            {
                ["version"] = AppSettings.CurrentVersion,
                ["topmost"] = s.Topmost,
                ["minimizeToTray"] = s.MinimizeToTray,
                ["showToasts"] = s.ShowToasts,
                ["stopAllHotkey"] = s.StopAllHotkey.ToStorage(),
                ["recordHotkey"] = s.RecordHotkey.ToStorage(),
                ["startDelaySec"] = s.StartDelaySec,
                ["updateCheck"] = s.UpdateCheck.HasValue ? (object)s.UpdateCheck.Value : null,
                ["lastUpdateCheck"] = s.LastUpdateCheckUtc.HasValue
                    ? s.LastUpdateCheckUtc.Value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)
                    : null,
                ["window"] = new Dictionary<string, object>
                {
                    ["left"] = s.WindowLeft,
                    ["top"] = s.WindowTop,
                    ["width"] = s.WindowWidth,
                    ["height"] = s.WindowHeight,
                    ["maximized"] = s.WindowMaximized,
                },
                ["selectedIndex"] = s.SelectedIndex,
                ["macros"] = macros,
            };
            return Json.Write(root);
        }

        /// <summary>JSON 글을 읽는다. JSON 객체가 아니면 FormatException.</summary>
        public static AppSettings FromJson(string json) => FromJson(json, out _);

        /// <summary>JSON 글을 읽고, 값이 있는데 모양이 틀려 기본값으로 바꾼 것(problems)도 알려 준다.</summary>
        public static AppSettings FromJson(string json, out List<string> problems)
        {
            var parsed = Json.Parse(json);
            if (!(parsed is Dictionary<string, object>)) throw new FormatException("설정 파일 맨 바깥이 객체가 아닙니다");
            problems = new List<string>();
            var o = new JsonObj(parsed, problems);

            // 기본값은 모델 클래스 한 곳에만 둔다: 새로 만든 객체의 값을 '없을 때 값'으로 쓴다.
            var s = new AppSettings();
            s.LoadedVersion = o.Int("version", AppSettings.CurrentVersion, 0, int.MaxValue);
            s.Topmost = o.Bool("topmost", s.Topmost);
            s.MinimizeToTray = o.Bool("minimizeToTray", s.MinimizeToTray);
            s.ShowToasts = o.Bool("showToasts", s.ShowToasts);
            s.StartDelaySec = o.Int("startDelaySec", s.StartDelaySec, 0, 10);
            if (o.Has("stopAllHotkey")) s.StopAllHotkey = ParseKey(o, "stopAllHotkey");
            if (o.Has("recordHotkey")) s.RecordHotkey = ParseKey(o, "recordHotkey");
            s.UpdateCheck = o.NullableBool("updateCheck");
            s.LastUpdateCheckUtc = ParseUtc(o, "lastUpdateCheck");

            var w = o.Obj("window");
            s.WindowLeft = w.Dbl("left", s.WindowLeft);
            s.WindowTop = w.Dbl("top", s.WindowTop);
            s.WindowWidth = Math.Max(400, w.Dbl("width", s.WindowWidth));
            s.WindowHeight = Math.Max(300, w.Dbl("height", s.WindowHeight));
            s.WindowMaximized = w.Bool("maximized", s.WindowMaximized);

            foreach (var item in o.Arr("macros"))
            {
                if (item is Dictionary<string, object>) s.Macros.Add(MacroFromObj(new JsonObj(item, problems)));
                else if (item != null) o.Report("macros[]", item);
            }
            s.SelectedIndex = o.Int("selectedIndex", 0, 0, Math.Max(0, s.Macros.Count - 1));
            return s;
        }

        private static Dictionary<string, object> MacroToObj(Macro m)
        {
            var steps = new List<object>();
            foreach (var st in m.Steps) steps.Add(StepToObj(st));
            return new Dictionary<string, object>
            {
                ["id"] = m.Id,
                ["name"] = m.Name,
                ["enabled"] = m.Enabled,
                ["hotkey"] = m.Hotkey.ToStorage(),
                ["intervalMs"] = m.IntervalMs,
                ["repeat"] = EnumName(m.Repeat),
                ["repeatCount"] = m.RepeatCount,
                ["steps"] = steps,
            };
        }

        private static Macro MacroFromObj(JsonObj o)
        {
            var m = new Macro();
            m.Id = o.Str("id", null);
            m.Name = o.Str("name", m.Name);
            m.Enabled = o.Bool("enabled", m.Enabled);
            m.Hotkey = ParseKey(o, "hotkey");
            m.IntervalMs = o.Int("intervalMs", m.IntervalMs, Macro.MinIntervalMs, Macro.MaxIntervalMs);
            m.Repeat = o.Enum("repeat", m.Repeat);
            m.RepeatCount = o.Int("repeatCount", m.RepeatCount, 1, Macro.MaxRepeatCount);
            foreach (var item in o.Arr("steps"))
            {
                if (item is Dictionary<string, object>) m.Steps.Add(StepFromObj(new JsonObj(item, o.Problems)));
                else if (item != null) o.Report("steps[]", item);
            }
            return m;
        }

        /// <summary>"2026-12-03T10:00:00Z" 같은 UTC 시각 글을 읽는다. 없으면 null, 모양이 틀리면 문제로 적고 null.</summary>
        private static DateTime? ParseUtc(JsonObj o, string key)
        {
            string text = o.Str(key, null);
            if (text == null) return null;
            if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t))
                return DateTime.SpecifyKind(t, DateTimeKind.Utc);
            o.Report(key, text);
            return null;
        }

        /// <summary>단축키 글을 읽는다. 글이 있는데 알 수 없는 키면 문제로 적고 '없음'.</summary>
        private static KeyCombo ParseKey(JsonObj o, string key)
        {
            string text = o.Str(key, "");
            var k = KeyCombo.Parse(text);
            if (k.IsEmpty && !string.IsNullOrWhiteSpace(text)) o.Report(key, text);
            return k;
        }

        private static Dictionary<string, object> StepToObj(MacroStep s)
        {
            var d = new Dictionary<string, object> { ["kind"] = EnumName(s.Kind) };
            switch (s.Kind)
            {
                case StepKind.Click:
                    d["button"] = EnumName(s.Button);
                    d["clicks"] = s.ClickCount;
                    AddPosition(d, s);
                    d["returnCursor"] = s.ReturnCursor;
                    d["holdMs"] = s.HoldMs;
                    break;
                case StepKind.Move:
                    AddPosition(d, s);
                    break;
                case StepKind.Key:
                    d["key"] = s.Key.ToStorage();
                    d["holdMs"] = s.HoldMs;
                    break;
                case StepKind.Text:
                    d["text"] = s.Text;
                    break;
                case StepKind.Wheel:
                    d["notches"] = s.WheelNotches;
                    AddPosition(d, s);
                    d["returnCursor"] = s.ReturnCursor;
                    break;
            }
            d["delayMs"] = s.DelayMs.HasValue ? (object)s.DelayMs.Value : null;
            return d;
        }

        private static void AddPosition(Dictionary<string, object> d, MacroStep s)
        {
            d["position"] = EnumName(s.Position);
            d["x"] = s.X;
            d["y"] = s.Y;
        }

        private static MacroStep StepFromObj(JsonObj o)
        {
            var s = new MacroStep();
            s.Kind = o.Enum("kind", s.Kind);
            s.Button = o.Enum("button", s.Button);
            s.ClickCount = o.Int("clicks", s.ClickCount, 1, 3);
            s.Position = o.Enum("position", s.Kind == StepKind.Move ? PositionMode.Fixed : s.Position);
            s.X = o.Int("x", s.X);
            s.Y = o.Int("y", s.Y);
            s.ReturnCursor = o.Bool("returnCursor", s.ReturnCursor);
            s.HoldMs = o.Int("holdMs", s.HoldMs, 0, MacroStep.MaxHoldMs);
            s.Key = ParseKey(o, "key");
            s.Text = o.Str("text", s.Text);
            s.WheelNotches = o.Int("notches", s.WheelNotches, -MacroStep.MaxWheelNotches, MacroStep.MaxWheelNotches);
            s.DelayMs = o.NullableInt("delayMs", Macro.MinIntervalMs, Macro.MaxIntervalMs);
            return s;
        }

        /// <summary>열거형 이름을 첫 글자만 소문자로(예: UntilStopped → untilStopped).</summary>
        private static string EnumName<T>(T value) where T : struct
        {
            var n = value.ToString();
            return n.Length == 0 ? n : char.ToLowerInvariant(n[0]) + n.Substring(1);
        }
    }
}
