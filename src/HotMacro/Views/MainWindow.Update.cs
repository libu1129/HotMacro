using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using HotMacro.Native;
using HotMacro.Services;

namespace HotMacro.Views
{
    /// <summary>주 창의 새 버전 확인·업데이트.</summary>
    public partial class MainWindow
    {
        /// <summary>새 판을 띄운 뒤 곧바로 끝나지 않는지(백신이 막거나 시작하자마자 죽음) 지켜보는 시간.</summary>
        private const int RestartWatchMs = 1500;

        private readonly UpdateService _updates = UpdateService.GitHub;
        private DispatcherTimer _updateTimer;
        private UpdateInfo _available;   // 상태 줄에 알리고 있는 새 판
        private bool _updateDismissed;   // '나중에'를 눌렀다: 이번 실행 동안은 다시 알리지 않는다
        private bool _updateChecking;
        private bool _updateInstalling;
        private bool _updateCritical;    // 바꿔 끼운 뒤 새 판이 살아 있는지 보는 중: 닫기를 미룬다(OnClosing)
        private bool _closeAfterUpdate;  // 그동안 닫기를 눌렀다

        /// <summary>새 버전 확인 한 번의 결과.</summary>
        private sealed class UpdateCheckResult
        {
            public UpdateInfo Newer; // 새 판(없으면 null)
            public string Error;     // 확인하지 못한 까닭(되면 null)
        }

        /// <summary>
        /// 업데이트로 뜬 새 판이 창을 그린 뒤: 앞 실행이 옮겨 둔 전 판(넘겨받은 경로 그 파일만)과 받다 남은 파일을 뒤에서 지운다.
        /// 창을 그리기 전에 죽으면 전 판이 남아 사용자가 이름을 바꿔 되돌릴 수 있다.
        /// </summary>
        private void CleanupAfterUpdate()
        {
            string exe = SystemTweaks.ExePath, old = _updatedFrom;
            if (old != null) Task.Run(() => UpdateService.CleanupAfterUpdate(exe, old));
            else Task.Run(() => UpdateService.TryDelete(exe + ".download")); // 받는 중에 끝내 남은 파일(이 앱만 쓰는 이름)
        }

        /// <summary>
        /// 창이 처음 그려진 뒤 한 번: 처음이면 확인할지 묻고, 켜 두었으면 하루가 지났을 때 확인한다
        /// (켜 둔 동안은 한 시간마다 하루가 지났는지 본다).
        /// </summary>
        private void StartUpdateChecks()
        {
            if (_settings.UpdateCheck == null)
            {
                var answer = MessageBox.Show(this,
                    "새 버전이 나왔는지 확인할까요?\n\n"
                    + "켜 두면 하루 한 번 GitHub에 접속해 최신 버전 번호를 봅니다. 새 버전이 있으면 창 아래에 알려 드리고, "
                    + "'업데이트'를 누를 때만 받아서 바꿉니다.\n\n나중에 설정에서 바꿀 수 있습니다.",
                    "HotMacro", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes);
                _settings.UpdateCheck = answer == MessageBoxResult.Yes; // 타이머를 만들기 전이라 확인은 아래에서 한다
            }

            _updateTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromHours(1) };
            _updateTimer.Tick += (s, e) => CheckForUpdateIfDue();
            _updateTimer.Start();
            CheckForUpdateIfDue();
        }

        /// <summary>
        /// 켜 두었고 마지막 확인에서 하루가 지났으면 조용히 확인한다(실패해도 알리지 않고 다음에 다시).
        /// 새 판을 알리는 중이거나 '나중에'를 눌렀으면 이번 실행 동안은 다시 확인하지 않는다.
        /// </summary>
        private void CheckForUpdateIfDue()
        {
            if (_exiting || _settings.UpdateCheck != true || _available != null || _updateDismissed) return;
            if (!UpdateService.IsDue(_settings.LastUpdateCheckUtc, DateTime.UtcNow)) return;
            _ = CheckForUpdateAsync(manual: false);
        }

        /// <summary>설정에서 확인을 켜거나 껐다.</summary>
        private void UpdateCheckChanged()
        {
            if (_settings.UpdateCheck == true)
            {
                if (_updateTimer != null) CheckForUpdateIfDue(); // 첫 질문 전(창이 그려지기 전)이면 StartUpdateChecks가 한다
            }
            else if (!_updateInstalling)
            {
                _available = null; // 껐으면 알림도 거둔다('나중에'와 달리 다시 켜면 곧 확인)
                _vm.UpdateNotice = null;
            }
        }

        /// <summary>
        /// GitHub에서 최신 판을 읽고, 새 판이면 상태 줄에 알린다. 이미 확인·업데이트 중이면 null.
        /// 새 판이 없을 때만 확인 시각을 남긴다. 새 판을 찾았으면 확인 시각을 비워, 다음 시작 때 다시 확인해 알린다
        /// (받기 전까지는 시작할 때마다. '지금 확인'으로 찾았을 때도 같다).
        /// </summary>
        private async Task<UpdateCheckResult> CheckForUpdateAsync(bool manual)
        {
            if (_updateChecking || _updateInstalling) return null;
            _updateChecking = true;
            try
            {
                var updates = _updates;
                var info = await Task.Run(() => updates.FetchLatest());
                if (_exiting || _updateInstalling) return null;
                if (!manual && _settings.UpdateCheck != true) return null; // 확인하는 사이 설정에서 껐다
                if (info == null || !UpdateService.IsNewer(info.Version, UpdateService.CurrentVersion))
                {
                    _settings.LastUpdateCheckUtc = DateTime.UtcNow;
                    _settings.MarkDirty();
                    return new UpdateCheckResult();
                }
                if (_settings.LastUpdateCheckUtc != null)
                {
                    _settings.LastUpdateCheckUtc = null;
                    _settings.MarkDirty();
                }
                ShowUpdateNotice(info);
                return new UpdateCheckResult { Newer = info };
            }
            catch (UpdateException ex)
            {
                return new UpdateCheckResult { Error = ex.Message };
            }
            catch (Exception ex)
            {
                SystemTweaks.LogError(_store.FolderPath, ex);
                return new UpdateCheckResult { Error = "확인하다가 예상하지 못한 오류가 났습니다: " + ex.Message };
            }
            finally
            {
                _updateChecking = false;
            }
        }

        private void ShowUpdateNotice(UpdateInfo info)
        {
            _available = info;
            _updateDismissed = false;
            _vm.UpdateNotice = $"새 버전({info.VersionText})이 나왔습니다 · 지금 {UpdateService.Short(UpdateService.CurrentVersion)}";
        }

        /// <summary>'나중에': 이번 실행 동안 알림을 숨긴다(다음에 시작하면 다시 확인해 알린다).</summary>
        private void DismissUpdateNotice()
        {
            if (_updateInstalling) return;
            _available = null;
            _updateDismissed = true;
            _vm.UpdateNotice = null;
        }

        /// <summary>
        /// 알린 새 판으로 바꾼다: 묻고 → 매크로를 멈추고 설정을 저장하고 → 받아서 확인하고 → 바꿔 끼우고 → 새 판을 띄워
        /// 곧바로 죽지 않는지 보고 → 끝낸다. 그동안 화면은 막아 둔다(설정 창 같은 모달 창이 끼어 열린 채 끝나지 않게).
        /// 바꿔 끼우기부터는 UI 스레드에서 한다(그사이 '끝내기'가 끼어 실행 파일이 빈 채로 남지 않게).
        /// 실패하면 지금 판으로 계속 돌고, 받기 페이지를 열지 묻는다.
        /// </summary>
        private async void InstallUpdate(bool confirmed)
        {
            var info = _available;
            if (info == null || _updateInstalling || _exiting) return;
            if (!info.CanInstall)
            {
                // 설정 창에서 이미 '받기 페이지를 열까요?'에 답했으면(confirmed) 다시 묻지 않는다.
                if (confirmed || MessageBox.Show(this, $"새 버전({info.VersionText})은 자동으로 받을 수 있는 파일이 릴리스에 없습니다.\n\n받기 페이지를 열까요?",
                        "HotMacro", MessageBoxButton.YesNo, MessageBoxImage.Information, MessageBoxResult.Yes) == MessageBoxResult.Yes)
                    OpenUpdatePage();
                return;
            }
            if (!confirmed && MessageBox.Show(this,
                    $"새 버전({info.VersionText})을 받아 바꿔 끼우고 HotMacro를 다시 시작합니다. 돌고 있는 매크로는 멈춥니다.\n\n계속할까요?",
                    "HotMacro", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes) != MessageBoxResult.Yes)
                return;
            if (_updateInstalling || _exiting) return;

            string exe = SystemTweaks.ExePath;
            _runs?.StopAll();
            _saveTimer.Stop();
            if (!SaveNow())
            {
                MessageBox.Show(this, "설정을 저장하지 못해 업데이트하지 않았습니다. 저장 문제를 먼저 해결하세요.\n\n" + _vm.SaveProblem,
                    "HotMacro", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            _updateInstalling = true;
            _closeAfterUpdate = false;
            RefreshHotkeys(); // 업데이트하는 동안은 단축키를 풀어 매크로가 다시 켜지지 않게
            _vm.IsUpdating = true;
            View.IsEnabled = false;
            string notice = _vm.UpdateNotice;
            _vm.UpdateNotice = $"새 버전({info.VersionText})을 받는 중…";
            try
            {
                var updates = _updates;
                // 알린 뒤 며칠 지났을 수 있어(더 새 판이 나오거나 첨부가 바뀜) 받기 직전에 최신 정보를 다시 읽는다.
                var fresh = await Task.Run(() => updates.FetchLatest());
                if (fresh == null || !UpdateService.IsNewer(fresh.Version, UpdateService.CurrentVersion))
                    throw new UpdateException("GitHub에 지금보다 새 버전이 없습니다(릴리스가 내려갔을 수 있습니다).");
                if (!fresh.CanInstall) throw new UpdateException($"새 버전({fresh.VersionText})은 자동으로 받을 수 있는 파일이 릴리스에 없습니다.");
                if (_exiting) return;
                info = fresh;
                _vm.UpdateNotice = $"새 버전({info.VersionText})을 받는 중…";
                string downloaded = await Task.Run(() => updates.Prepare(info, exe, CancellationToken.None));
                if (_exiting)
                {
                    UpdateService.TryDelete(downloaded); // 받는 사이 끝내기를 눌렀다
                    return;
                }
                string old = UpdateService.Swap(exe, downloaded);
                _updateCritical = true; // 여기서부터 새 판이 살아 있는지 볼 때까지는 닫기를 미룬다
                try
                {
                    Process started;
                    try
                    {
                        started = UpdateService.StartRestarted(exe, old);
                    }
                    catch (Exception ex) when (ex is Win32Exception || ex is InvalidOperationException || ex is IOException)
                    {
                        UpdateService.UndoSwap(exe, old);
                        throw new UpdateException("새 버전을 실행하지 못해 전 버전으로 되돌렸습니다: " + ex.Message, ex);
                    }
                    using (started)
                    {
                        NativeMethods.AllowSetForegroundWindow(started.Id); // 새 판 창이 뒤에 숨지 않게(실패해도 그만)
                        _vm.UpdateNotice = $"새 버전({info.VersionText})으로 다시 시작하는 중…";
                        // 새 판은 이 실행이 끝나기를 기다리며 살아 있어야 한다. 곧바로 끝났으면 백신이 막았거나 시작하자마자 죽은 것이다.
                        if (await Task.Run(() => started.WaitForExit(RestartWatchMs)))
                        {
                            int code = started.ExitCode;
                            UpdateService.UndoSwap(exe, old);
                            throw new UpdateException($"새 버전이 뜨자마자 끝나(끝 코드 {code}) 전 버전으로 되돌렸습니다. 백신이 새 파일을 막았을 수 있습니다.");
                        }
                    }
                }
                finally
                {
                    _updateCritical = false;
                }
            }
            catch (Exception ex)
            {
                if (!(ex is UpdateException)) SystemTweaks.LogError(_store.FolderPath, ex);
                _updateInstalling = false;
                _vm.IsUpdating = false;
                View.IsEnabled = true;
                _vm.UpdateNotice = notice;
                if (_exiting) return;
                RefreshHotkeys();
                if (_closeAfterUpdate)
                {
                    // 지켜보는 사이 닫기를 눌렀다: 실패만 알리고 끝낸다.
                    MessageBox.Show(this, "업데이트하지 못했습니다.\n\n" + ex.Message, "HotMacro", MessageBoxButton.OK, MessageBoxImage.Warning);
                    ExitApp();
                    return;
                }
                if (MessageBox.Show(this,
                        "업데이트하지 못했습니다.\n\n" + ex.Message
                        + "\n\n받기 페이지를 열까요? 거기서 HotMacro.exe를 받아 지금 쓰는 파일과 바꾸면 됩니다.",
                        "HotMacro", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes)
                    OpenUpdatePage();
                return;
            }
            if (!_exiting) ExitApp(); // 새 판은 이 실행이 끝나기를(단일 실행 자리가 빌 때까지) 기다렸다가 뜬다
        }

        private void OpenUpdatePage()
        {
            if (!_updates.OpenPage())
                MessageBox.Show(this, "브라우저를 열지 못했습니다. 이 주소로 가세요:\n" + _updates.PageUrl, "HotMacro",
                    MessageBoxButton.OK, MessageBoxImage.Information);
        }

        /// <summary>설정 창의 '지금 확인': 켜 두지 않았어도 바로 확인하고, 새 판이면 지금 업데이트할지 묻는다.</summary>
        private async void CheckUpdateFromSettings(SettingsWindow w, SettingsViewModel vm, Action installAfterClose)
        {
            bool closed = false;
            EventHandler onClosed = (s, e) => closed = true;
            w.Closed += onClosed;
            vm.IsCheckingUpdate = true;
            vm.UpdateStatus = "확인하는 중…";
            try
            {
                var r = await CheckForUpdateAsync(manual: true);
                if (r == null) vm.UpdateStatus = _updateInstalling ? "업데이트하는 중입니다." : "이미 확인하는 중입니다. 잠시 뒤 다시 누르세요.";
                else if (r.Error != null) vm.UpdateStatus = r.Error;
                else if (r.Newer == null) vm.UpdateStatus = $"최신 버전입니다({UpdateService.Short(UpdateService.CurrentVersion)}).";
                else
                {
                    vm.UpdateStatus = $"새 버전({r.Newer.VersionText})이 있습니다.";
                    if (!closed && MessageBox.Show(w,
                            $"새 버전({r.Newer.VersionText})이 나왔습니다(지금 {UpdateService.Short(UpdateService.CurrentVersion)}).\n\n"
                            + (r.Newer.CanInstall
                                ? "지금 받아 바꿔 끼우고 HotMacro를 다시 시작할까요? 돌고 있는 매크로는 멈춥니다."
                                : "자동으로 받을 수 있는 파일이 없어 받기 페이지로 안내합니다. 지금 열까요?"),
                            "HotMacro", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes) == MessageBoxResult.Yes
                        && !closed)
                    {
                        installAfterClose();
                        w.Close();
                    }
                }
            }
            finally
            {
                vm.IsCheckingUpdate = false;
                w.Closed -= onClosed;
            }
        }
    }
}
