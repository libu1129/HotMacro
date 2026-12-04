using System;
using System.IO;
using System.Linq;

namespace HotMacro.Tests
{
    /// <summary>
    /// 시험 실행: HotMacro.Tests.exe [그림 폴더] [--core|--ui] [--aero2]
    /// 사용자 화면 시험: HotMacro.Tests.exe --interactive [결과 폴더] · 그 업데이트 흐름 세션 0 미리 돌리기: --update-dry [결과 폴더]
    /// 실패가 하나라도 있으면 1을 돌려준다.
    /// </summary>
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            if (args.Contains("--update-dry"))
            {
                // 세션 0에서 사용자 화면 업데이트 시험을 실제 입력 없이 미리 돌린다(옛 판은 tests\make-update-old.ps1로 만든다).
                string dir = args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal))
                             ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "update-dry");
                return InteractiveTests.Run(dir, updateDry: true);
            }
            if (args.Contains("--interactive"))
            {
                // 사용자 화면에서만: 실제 클릭·키·단축키·간격을 시험 창에 보내 본다.
                string dir = args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal))
                             ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "interactive");
                return InteractiveTests.Run(dir);
            }
            string outDir = args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal))
                            ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "shots");
            bool core = !args.Contains("--ui");
            bool ui = !args.Contains("--core");

            if (core)
            {
                CoreTests.RunAll();
                UpdateTests.RunAll();
            }
            if (ui) UiTests.RunAll(outDir, args.Contains("--aero2"));

            Console.WriteLine();
            Console.WriteLine($"통과 {T.Passed} · 실패 {T.Failures.Count}" + (T.PassedOnRetry > 0 ? $" · 시간 시험 {T.PassedOnRetry}개는 다시 해서 통과(부하)" : ""));
            foreach (var f in T.Failures) Console.WriteLine("  - " + f);
            return T.Failures.Count == 0 ? 0 : 1;
        }
    }
}
