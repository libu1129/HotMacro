using System;
using System.Collections.Generic;
using System.Globalization;

namespace HotMacro.Model
{
    /// <summary>수식키 묶음. 값은 RegisterHotKey의 MOD_ALT·MOD_CONTROL·MOD_SHIFT·MOD_WIN과 같다.</summary>
    [Flags]
    public enum KeyMods
    {
        None = 0,
        Alt = 1,
        Ctrl = 2,
        Shift = 4,
        Win = 8,
    }

    /// <summary>수식키 + 키 하나(가상 키 코드). 단축키와 '키 입력' 단계에 함께 쓴다.</summary>
    public readonly struct KeyCombo : IEquatable<KeyCombo>
    {
        public KeyCombo(KeyMods mods, int vk)
        {
            Mods = vk == 0 ? KeyMods.None : mods;
            Vk = vk;
        }

        public KeyMods Mods { get; }
        public int Vk { get; }
        public bool IsEmpty => Vk == 0;
        public static KeyCombo None => default;

        public bool Has(KeyMods m) => (Mods & m) == m && m != KeyMods.None;

        /// <summary>화면에 보일 이름. 예: "Ctrl + Shift + F6".</summary>
        public string Display
        {
            get
            {
                if (IsEmpty) return "없음";
                var parts = new List<string>(5);
                if (Has(KeyMods.Ctrl)) parts.Add("Ctrl");
                if (Has(KeyMods.Alt)) parts.Add("Alt");
                if (Has(KeyMods.Shift)) parts.Add("Shift");
                if (Has(KeyMods.Win)) parts.Add("Win");
                parts.Add(KeyNames.Display(Vk));
                return string.Join(" + ", parts);
            }
        }

        public override string ToString() => Display;

        /// <summary>설정 파일에 남길 문자열. 예: "Ctrl+Shift+F6". 없으면 빈 문자열.</summary>
        public string ToStorage()
        {
            if (IsEmpty) return "";
            var parts = new List<string>(5);
            if (Has(KeyMods.Ctrl)) parts.Add("Ctrl");
            if (Has(KeyMods.Alt)) parts.Add("Alt");
            if (Has(KeyMods.Shift)) parts.Add("Shift");
            if (Has(KeyMods.Win)) parts.Add("Win");
            parts.Add(KeyNames.StorageName(Vk));
            return string.Join("+", parts);
        }

        /// <summary>ToStorage 문자열을 읽는다. 알 수 없으면 None.</summary>
        public static KeyCombo Parse(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return None;
            var tokens = s.Split('+');
            var mods = KeyMods.None;
            for (int i = 0; i < tokens.Length - 1; i++)
            {
                switch (tokens[i].Trim().ToLowerInvariant())
                {
                    case "ctrl":
                    case "control": mods |= KeyMods.Ctrl; break;
                    case "alt": mods |= KeyMods.Alt; break;
                    case "shift": mods |= KeyMods.Shift; break;
                    case "win": mods |= KeyMods.Win; break;
                    default: return None;
                }
            }
            int vk = KeyNames.FromStorage(tokens[tokens.Length - 1].Trim());
            return vk == 0 ? None : new KeyCombo(mods, vk);
        }

        public bool Equals(KeyCombo other) => Vk == other.Vk && Mods == other.Mods;
        public override bool Equals(object obj) => obj is KeyCombo k && Equals(k);
        public override int GetHashCode() => (Vk * 397) ^ (int)Mods;
        public static bool operator ==(KeyCombo a, KeyCombo b) => a.Equals(b);
        public static bool operator !=(KeyCombo a, KeyCombo b) => !a.Equals(b);
    }

    /// <summary>가상 키 코드 ↔ 저장 이름·화면 이름.</summary>
    public static class KeyNames
    {
        private static readonly Dictionary<int, string> StorageByVk = new Dictionary<int, string>();
        private static readonly Dictionary<int, string> DisplayByVk = new Dictionary<int, string>();
        private static readonly Dictionary<string, int> VkByStorage = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        static KeyNames()
        {
            for (int i = 0; i < 24; i++) Add(0x70 + i, "F" + (i + 1));
            for (char c = 'A'; c <= 'Z'; c++) Add(c, c.ToString());
            for (char c = '0'; c <= '9'; c++) Add(c, c.ToString());
            for (int i = 0; i <= 9; i++) Add(0x60 + i, "Num" + i, "Num " + i);
            Add(0x6A, "NumMultiply", "Num *");
            Add(0x6B, "NumAdd", "Num +");
            Add(0x6D, "NumSubtract", "Num -");
            Add(0x6E, "NumDecimal", "Num .");
            Add(0x6F, "NumDivide", "Num /");
            Add(0x08, "Backspace");
            Add(0x09, "Tab");
            Add(0x0D, "Enter");
            Add(0x13, "Pause");
            Add(0x14, "CapsLock", "Caps Lock");
            Add(0x15, "Hangul", "한/영");
            Add(0x19, "Hanja", "한자");
            Add(0x1B, "Esc");
            Add(0x20, "Space");
            Add(0x21, "PageUp", "Page Up");
            Add(0x22, "PageDown", "Page Down");
            Add(0x23, "End");
            Add(0x24, "Home");
            Add(0x25, "Left", "←");
            Add(0x26, "Up", "↑");
            Add(0x27, "Right", "→");
            Add(0x28, "Down", "↓");
            Add(0x2C, "PrintScreen", "Print Screen");
            Add(0x2D, "Insert");
            Add(0x2E, "Delete");
            Add(0x5D, "Apps", "메뉴 키");
            Add(0x90, "NumLock", "Num Lock");
            Add(0x91, "ScrollLock", "Scroll Lock");
            Add(0xAD, "VolumeMute", "음소거");
            Add(0xAE, "VolumeDown", "볼륨 -");
            Add(0xAF, "VolumeUp", "볼륨 +");
            Add(0xB0, "MediaNext", "다음 곡");
            Add(0xB1, "MediaPrev", "이전 곡");
            Add(0xB2, "MediaStop", "미디어 정지");
            Add(0xB3, "MediaPlayPause", "재생/일시정지");
            Add(0xBA, "OemSemicolon", ";");
            Add(0xBB, "OemPlus", "=");
            Add(0xBC, "OemComma", ",");
            Add(0xBD, "OemMinus", "-");
            Add(0xBE, "OemPeriod", ".");
            Add(0xBF, "OemSlash", "/");
            Add(0xC0, "OemTilde", "`");
            Add(0xDB, "OemOpenBracket", "[");
            Add(0xDC, "OemBackslash", "\\");
            Add(0xDD, "OemCloseBracket", "]");
            Add(0xDE, "OemQuote", "'");
            Add(0xE2, "Oem102", "\\ (102)");
        }

        private static void Add(int vk, string storage, string display = null)
        {
            StorageByVk[vk] = storage;
            DisplayByVk[vk] = display ?? storage;
            VkByStorage[storage] = vk;
        }

        public static string Display(int vk)
            => DisplayByVk.TryGetValue(vk, out var s) ? s : "키 0x" + vk.ToString("X2", CultureInfo.InvariantCulture);

        public static string StorageName(int vk)
            => StorageByVk.TryGetValue(vk, out var s) ? s : "VK" + vk.ToString("X2", CultureInfo.InvariantCulture);

        public static int FromStorage(string name)
        {
            if (string.IsNullOrEmpty(name)) return 0;
            if (VkByStorage.TryGetValue(name, out int vk)) return vk;
            if (name.Length == 4 && name.StartsWith("VK", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(name.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out vk)
                && vk > 0 && vk < 0xFF)
                return vk;
            return 0;
        }

        /// <summary>Ctrl·Alt·Shift·Win 자체인 가상 키인가(단독 키로는 받지 않는다).</summary>
        public static bool IsModifierVk(int vk)
            => vk == 0x10 || vk == 0x11 || vk == 0x12 || vk == 0x5B || vk == 0x5C
            || (vk >= 0xA0 && vk <= 0xA5);
    }
}
