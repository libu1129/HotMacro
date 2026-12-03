using System;
using System.Diagnostics;
using System.Windows;
using HotMacro.Model;
using HotMacro.Services;
using HotMacro.Views.Controls;

namespace HotMacro.Views
{
    /// <summary>설정 창의 상태.</summary>
    public sealed class SettingsViewModel : Observable
    {
        private string _problem;

        public SettingsViewModel(AppSettings settings, string filePath, bool isPortable, bool isElevated)
        {
            Settings = settings;
            FilePath = filePath;
            IsPortable = isPortable;
            IsElevated = isElevated;
        }

        public AppSettings Settings { get; }
        public string FilePath { get; }
        public bool IsPortable { get; }
        public bool IsElevated { get; }
        public string FilePathText => (IsPortable ? "휴대 모드 · " : "") + FilePath;
        public string VersionText => "HotMacro " + SystemTweaks.Version;
        public string Problem { get => _problem; set => Set(ref _problem, value); }
    }

    public partial class SettingsWindow : Window
    {
        public SettingsWindow(SettingsViewModel vm)
        {
            InitializeComponent();
            DataContext = vm;
            // 작은 화면에서도 아래 '닫기'가 보이게: 작업 영역보다 크면 스크롤한다.
            MaxHeight = SystemParameters.WorkArea.Height;
        }

        /// <summary>단축키 칸이 열리거나 닫혔다.</summary>
        public event Action<bool> HotkeyCaptureChanged;

        /// <summary>관리자 권한으로 다시 시작을 눌렀다.</summary>
        public event Action RestartElevatedRequested;

        private SettingsViewModel Vm => (SettingsViewModel)DataContext;

        private void OnCaptureChanged(object sender, RoutedPropertyChangedEventArgs<bool> e) => HotkeyCaptureChanged?.Invoke(e.NewValue);

        private void OnRejected(object sender, RoutedEventArgs e)
        {
            if (sender is HotkeyBox box) Vm.Problem = box.RejectReason;
        }

        private void OnClearStopAll(object sender, RoutedEventArgs e) => Vm.Settings.StopAllHotkey = KeyCombo.None;
        private void OnClearRecord(object sender, RoutedEventArgs e) => Vm.Settings.RecordHotkey = KeyCombo.None;

        private void OnRestartElevated(object sender, RoutedEventArgs e) => RestartElevatedRequested?.Invoke();

        private void OnOpenFolder(object sender, RoutedEventArgs e)
        {
            try
            {
                string folder = System.IO.Path.GetDirectoryName(Vm.FilePath);
                System.IO.Directory.CreateDirectory(folder);
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + folder + "\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Vm.Problem = "폴더를 열지 못했습니다: " + ex.Message;
            }
        }

        private void OnClose(object sender, RoutedEventArgs e) => Close();
    }
}
