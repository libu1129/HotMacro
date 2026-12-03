using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using HotMacro.Model;
using HotMacro.Views.Controls;

namespace HotMacro.Views
{
    /// <summary>주 화면. 버튼은 MainViewModel의 동작을 부른다.</summary>
    public partial class MainView : UserControl
    {
        public MainView()
        {
            InitializeComponent();
            KeyDown += OnViewKeyDown;
        }

        /// <summary>Ctrl+Z: 동작 목록이나 그 아래 단추에 포커스가 있을 때만 방금 지운 동작을 되살린다.</summary>
        private void OnViewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Z || Keyboard.Modifiers != ModifierKeys.Control) return;
            if (!(StepList.IsKeyboardFocusWithin || StepTools.IsKeyboardFocusWithin)) return;
            if (Vm?.CanUndoDelete != true) return;
            UndoAndFocus();
            e.Handled = true;
        }

        /// <summary>되살린 뒤 포커스를 그 동작으로 옮긴다(눌렀던 되돌리기 단추가 사라지므로).</summary>
        private void UndoAndFocus()
        {
            Vm.UndoDeleteStep();
            var step = Vm.SelectedStep;
            if (step == null) return;
            StepList.ScrollIntoView(step);
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (StepList.ItemContainerGenerator.ContainerFromItem(step) is ListBoxItem item) item.Focus();
                else StepList.Focus();
            }), DispatcherPriority.Loaded);
        }

        /// <summary>단축키 고르기 칸이 열리거나 닫혔다(창이 전역 단축키를 풀고 다시 건다).</summary>
        public event Action<bool> HotkeyCaptureChanged;

        /// <summary>설정 단추.</summary>
        public event Action SettingsRequested;

        private MainViewModel Vm => DataContext as MainViewModel;

        /// <summary>상태 줄의 새 버전 알림에서 [업데이트]를 눌렀다.</summary>
        public event Action UpdateRequested;

        /// <summary>상태 줄의 새 버전 알림에서 '나중에'를 눌렀다.</summary>
        public event Action UpdateDismissed;

        private void OnSettings(object sender, RoutedEventArgs e) => SettingsRequested?.Invoke();
        private void OnUpdate(object sender, RoutedEventArgs e) => UpdateRequested?.Invoke();
        private void OnUpdateLater(object sender, RoutedEventArgs e) => UpdateDismissed?.Invoke();
        private void OnAddMacro(object sender, RoutedEventArgs e) => Vm?.AddMacro();
        private void OnDuplicateMacro(object sender, RoutedEventArgs e) => Vm?.DuplicateMacro();
        private void OnMacroUp(object sender, RoutedEventArgs e) => Vm?.MoveMacro(-1);
        private void OnMacroDown(object sender, RoutedEventArgs e) => Vm?.MoveMacro(1);

        private void OnDeleteMacro(object sender, RoutedEventArgs e)
        {
            var vm = Vm;
            var m = vm?.SelectedMacro;
            if (m == null) return;
            var owner = Window.GetWindow(this);
            var answer = owner == null
                ? MessageBoxResult.Yes
                : MessageBox.Show(owner, $"'{m.Name}' 매크로를 지울까요?\n동작 {m.Steps.Count}개도 함께 지워집니다.", "HotMacro",
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
            if (answer == MessageBoxResult.Yes) vm.DeleteMacro();
        }

        private void OnStartStop(object sender, RoutedEventArgs e) => Vm?.StartOrStop();

        private void OnClearHotkey(object sender, RoutedEventArgs e)
        {
            var m = Vm?.SelectedMacro;
            if (m != null) m.Hotkey = KeyCombo.None;
        }

        private void OnHotkeyCaptureChanged(object sender, RoutedPropertyChangedEventArgs<bool> e)
        {
            HotkeyCaptureChanged?.Invoke(e.NewValue);
            if (Vm != null && e.NewValue)
                Vm.StatusMessage = "키를 누르세요. 그동안 모든 단축키를 잠시 풀고, 돌던 매크로는 멈춥니다.";
        }

        private void OnHotkeyRejected(object sender, RoutedEventArgs e)
        {
            if (Vm != null && sender is HotkeyBox box) Vm.StatusMessage = box.RejectReason;
        }

        private void OnAddStep(object sender, RoutedEventArgs e)
        {
            if (Vm == null || !(sender is FrameworkElement fe) || !(fe.Tag is string tag)) return;
            if (Enum.TryParse(tag, out StepKind kind)) Vm.AddStep(kind);
            StepList.ScrollIntoView(Vm.SelectedStep);
        }

        private void OnStepUp(object sender, RoutedEventArgs e) => Vm?.MoveStep(-1);
        private void OnStepDown(object sender, RoutedEventArgs e) => Vm?.MoveStep(1);
        private void OnDuplicateStep(object sender, RoutedEventArgs e) => Vm?.DuplicateStep();
        private void OnDeleteStep(object sender, RoutedEventArgs e) => Vm?.DeleteStep();
        private void OnUndoDeleteStep(object sender, RoutedEventArgs e)
        {
            if (Vm?.CanUndoDelete == true) UndoAndFocus();
        }
        private void OnPickPoint(object sender, RoutedEventArgs e) => Vm?.PickPointForSelectedStep();

        private void OnStepListKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Delete && Vm?.SelectedStep != null)
            {
                Vm.DeleteStep();
                e.Handled = true;
            }
        }
    }
}
