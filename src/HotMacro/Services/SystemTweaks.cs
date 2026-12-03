using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using HotMacro.Native;

namespace HotMacro.Services
{
    /// <summary>프로세스 설정·오류 기록·관리자 권한 같은 자잘한 시스템 일.</summary>
    public static class SystemTweaks
    {
        /// <summary>
        /// 창이 가려지거나 최소화돼도 실행 속도·타이머가 느슨해지지 않게 윈도우 전원 절약(EcoQoS·타이머 해상도 무시)을 끈다.
        /// 비트마다 따로 부르고, 옛 윈도우에서 실패하면 그대로 둔다.
        /// </summary>
        public static void OptOutOfPowerThrottling()
        {
            Set(NativeMethods.PROCESS_POWER_THROTTLING_EXECUTION_SPEED);
            Set(NativeMethods.PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION);
        }

        private static bool Set(uint bit)
        {
            var state = new NativeMethods.PROCESS_POWER_THROTTLING_STATE
            {
                Version = NativeMethods.PROCESS_POWER_THROTTLING_CURRENT_VERSION,
                ControlMask = bit,
                StateMask = 0,
            };
            try
            {
                return NativeMethods.SetProcessInformation(NativeMethods.GetCurrentProcess(), NativeMethods.ProcessPowerThrottling,
                    ref state, Marshal.SizeOf(typeof(NativeMethods.PROCESS_POWER_THROTTLING_STATE)));
            }
            catch (EntryPointNotFoundException)
            {
                return false;
            }
        }

        public static bool IsElevated()
        {
            try
            {
                using (var id = WindowsIdentity.GetCurrent())
                    return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>관리자 권한으로 이 exe를 다시 띄운다. 사용자가 UAC 창에서 거절하면 false.</summary>
        public static bool RestartElevated()
        {
            var psi = new ProcessStartInfo(ExePath, "--wait")
            {
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = Path.GetDirectoryName(ExePath) ?? "",
            };
            try
            {
                Process.Start(psi);
                return true;
            }
            catch (System.ComponentModel.Win32Exception)
            {
                return false; // 1223: 사용자가 거절
            }
        }

        public static string ExePath => Process.GetCurrentProcess().MainModule?.FileName ?? "";

        public static string Version
        {
            get
            {
                var v = typeof(SystemTweaks).Assembly.GetName().Version;
                return v == null ? "" : $"{v.Major}.{v.Minor}.{v.Build}";
            }
        }

        /// <summary>예상하지 못한 오류를 설정 폴더의 error.log에 남긴다. 실패해도 조용히 넘어간다.</summary>
        public static string LogError(string folder, Exception ex)
        {
            try
            {
                Directory.CreateDirectory(folder);
                string path = Path.Combine(folder, "error.log");
                var sb = new StringBuilder();
                sb.AppendLine("==== " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " · HotMacro " + Version + " · " + Environment.OSVersion);
                sb.AppendLine(ex.ToString());
                File.AppendAllText(path, sb.ToString(), Encoding.UTF8);
                return path;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
