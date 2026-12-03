using System.Globalization;

namespace HotMacro.Model
{
    /// <summary>밀리초를 사람이 읽기 쉬운 한국어로.</summary>
    public static class TimeText
    {
        public static string Format(long ms)
        {
            if (ms < 1000) return ms.ToString(CultureInfo.InvariantCulture) + "ms";
            if (ms < 60_000)
            {
                double s = ms / 1000.0;
                return s.ToString("0.###", CultureInfo.InvariantCulture) + "초";
            }
            long totalSec = ms / 1000;
            long remMs = ms % 1000;
            if (ms < 3_600_000)
            {
                long m = totalSec / 60, sec = totalSec % 60;
                string t = m + "분";
                if (sec > 0 || remMs > 0)
                    t += " " + (sec + remMs / 1000.0).ToString("0.###", CultureInfo.InvariantCulture) + "초";
                return t;
            }
            long h = totalSec / 3600, min = (totalSec % 3600) / 60, s2 = totalSec % 60;
            string r = h + "시간";
            if (min > 0) r += " " + min + "분";
            if (s2 > 0) r += " " + s2 + "초";
            return r;
        }

        /// <summary>간격이 짧을 때 붙이는 빠르기 안내. 예: "초당 약 10번".</summary>
        public static string Rate(int intervalMs)
        {
            if (intervalMs <= 0) return "";
            if (intervalMs < 1000)
            {
                double perSec = 1000.0 / intervalMs;
                return "초당 약 " + (perSec >= 10 ? perSec.ToString("0", CultureInfo.InvariantCulture)
                                                  : perSec.ToString("0.#", CultureInfo.InvariantCulture)) + "번";
            }
            if (intervalMs < 60_000)
            {
                double perMin = 60_000.0 / intervalMs;
                return "분당 약 " + perMin.ToString("0.#", CultureInfo.InvariantCulture) + "번";
            }
            return "";
        }
    }
}
