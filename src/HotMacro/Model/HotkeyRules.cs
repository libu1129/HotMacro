namespace HotMacro.Model
{
    /// <summary>전역 단축키로 쓸 수 있는 키인지 가린다.</summary>
    public static class HotkeyRules
    {
        /// <summary>쓸 수 없으면 까닭, 쓸 수 있으면 null.</summary>
        public static string Check(KeyCombo k)
        {
            if (k.IsEmpty) return null;
            if (KeyNames.IsModifierVk(k.Vk)) return "Ctrl·Alt·Shift만으로는 단축키를 만들 수 없습니다. 다른 키와 함께 누르세요.";
            if (k.Vk == 0x7B) return "F12는 윈도우가 디버거용으로 남겨 둔 키라 단축키로 쓸 수 없습니다.";
            if (k.Has(KeyMods.Win)) return "Win 키 조합은 윈도우가 쓰는 것이 많아 고를 수 없습니다.";
            // 단축키 칸이 키를 받는 중에 창을 닫으려고 누르면 그대로 단축키가 되어, 모든 프로그램에서 Alt+F4가 창을 닫지 못하게 된다.
            if (k.Vk == 0x73 && k.Mods == KeyMods.Alt) return "Alt+F4는 창 닫기 키라 단축키로 쓸 수 없습니다.";
            if (IsTypingKey(k.Vk) && !k.Has(KeyMods.Ctrl) && !k.Has(KeyMods.Alt))
                return KeyNames.Display(k.Vk) + " 키는 글자 입력·편집에 쓰여서 단독(또는 Shift와)으로는 단축키로 쓸 수 없습니다. Ctrl이나 Alt와 함께 누르세요.";
            return null;
        }

        /// <summary>단독으로 단축키를 걸면 다른 프로그램에서 타자·편집을 못 하게 되는 키.</summary>
        public static bool IsTypingKey(int vk)
        {
            if (vk >= 0x30 && vk <= 0x39) return true;   // 숫자
            if (vk >= 0x41 && vk <= 0x5A) return true;   // 글자
            if (vk >= 0x60 && vk <= 0x6F) return true;   // 숫자판
            if (vk >= 0xBA && vk <= 0xC0) return true;   // ; = , - . / `
            if (vk >= 0xDB && vk <= 0xDF) return true;   // [ \ ] '
            if (vk == 0xE2) return true;
            switch (vk)
            {
                case 0x08: // Backspace
                case 0x09: // Tab
                case 0x0D: // Enter
                case 0x14: // CapsLock
                case 0x15: // 한/영
                case 0x19: // 한자
                case 0x1B: // Esc
                case 0x20: // Space
                case 0x21: case 0x22: case 0x23: case 0x24: // PageUp PageDown End Home
                case 0x25: case 0x26: case 0x27: case 0x28: // 방향키
                case 0x2D: case 0x2E: // Insert Delete
                case 0x90: // NumLock
                    return true;
                default:
                    return false;
            }
        }
    }
}
