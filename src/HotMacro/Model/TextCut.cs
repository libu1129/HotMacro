namespace HotMacro.Model
{
    /// <summary>글을 자를 때 이모지 같은 서로게이트 쌍을 반으로 가르지 않는다.</summary>
    internal static class TextCut
    {
        /// <summary>앞에서 max 단위(UTF-16)까지. 마지막이 쌍의 앞 반쪽이면 하나 덜 자른다.</summary>
        public static string Head(string s, int max)
        {
            if (s == null || s.Length <= max) return s;
            int cut = max;
            if (cut > 0 && char.IsHighSurrogate(s[cut - 1])) cut--;
            return s.Substring(0, cut);
        }
    }
}
