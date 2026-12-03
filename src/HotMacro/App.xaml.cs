using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using HotMacro.Model;
using HotMacro.Services;
using HotMacro.Views;

namespace HotMacro
{
    public partial class App : Application
    {
        /// <summary>오류 기록을 남길 폴더(설정 파일과 같은 곳).</summary>
        public string LogFolder { get; set; }

        protected override void OnStartup(StartupEventArgs e)
        {
            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += (s, a) =>
            {
                if (a.ExceptionObject is Exception ex) SystemTweaks.LogError(LogFolder, ex);
            };
            TaskScheduler.UnobservedTaskException += (s, a) =>
            {
                SystemTweaks.LogError(LogFolder, a.Exception);
                a.SetObserved();
            };
            base.OnStartup(e);
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            string path = SystemTweaks.LogError(LogFolder, e.Exception);
            e.Handled = true;
            MessageBox.Show(
                "예상하지 못한 오류가 났습니다. 계속 쓸 수는 있지만, 이상하면 HotMacro를 다시 시작하세요.\n\n"
                + e.Exception.Message + (path != null ? "\n\n기록: " + path : ""),
                "HotMacro", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>프로그램 시작점.</summary>
    public static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            // 모니터마다 배율이 다를 때 창을 다시 그리게 한다(exe.config 없이 단일 파일로 두기 위해 코드로 켠다).
            AppContext.SetSwitch("Switch.System.Windows.DoNotScaleForDpiChanges", false);

            bool restarted = args.Any(a => string.Equals(a, "--wait", StringComparison.OrdinalIgnoreCase));
            using (var single = SingleInstance.Acquire(restarted ? 8000 : 0))
            {
                if (!single.IsFirst)
                {
                    if (!single.SignalFirstInstance())
                        MessageBox.Show("HotMacro가 이미 (관리자 권한으로) 실행 중입니다.", "HotMacro",
                            MessageBoxButton.OK, MessageBoxImage.Information);
                    return 0;
                }

                SystemTweaks.OptOutOfPowerThrottling();
                System.Windows.Forms.Application.EnableVisualStyles();

                var store = SettingsStore.CreateDefault(System.IO.Path.GetDirectoryName(SystemTweaks.ExePath));
                AppSettings settings;
                string notice;
                try
                {
                    settings = store.Load(out notice);
                }
                catch (Exception ex)
                {
                    SystemTweaks.LogError(store.FolderPath, ex);
                    settings = AppSettings.CreateDefault();
                    notice = "설정을 읽다가 문제가 생겨 기본 설정으로 시작합니다: " + ex.Message;
                }

                var app = new App { LogFolder = store.FolderPath };
                app.InitializeComponent();
                var window = new MainWindow(store, settings, notice, single);
                window.Show();
                return app.Run();
            }
        }
    }
}
