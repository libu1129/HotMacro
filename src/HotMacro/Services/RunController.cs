using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Threading;
using HotMacro.Engine;
using HotMacro.Model;
using HotMacro.Native;

namespace HotMacro.Services
{
    /// <summary>
    /// 매크로 실행을 켜고 끈다. 화면 스레드에서만 부른다.
    /// 실행 스레드가 끝나면 화면 스레드로 넘겨 상태를 고친다.
    /// </summary>
    public sealed class RunController
    {
        private readonly Func<IInputSink> _sinkFactory;
        private readonly Dispatcher _dispatcher;
        private readonly Dictionary<Macro, MacroRun> _runs = new Dictionary<Macro, MacroRun>();
        private readonly Dictionary<Macro, DispatcherTimer> _countdowns = new Dictionary<Macro, DispatcherTimer>();
        private readonly DispatcherTimer _poll;
        private readonly bool _needTimerResolution;
        private bool _timerResolutionOn;

        public RunController(Func<IInputSink> sinkFactory, Dispatcher dispatcher, bool needTimerResolution)
        {
            _sinkFactory = sinkFactory ?? throw new ArgumentNullException(nameof(sinkFactory));
            _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
            _needTimerResolution = needTimerResolution;
            _poll = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMilliseconds(150) };
            _poll.Tick += (s, e) => UpdateProgress();
        }

        /// <summary>알릴 일(시작·멈춤·오류). (매크로, 글, 좋은 소식인가)</summary>
        public event Action<Macro, string, bool> Notify;
        /// <summary>실행 스레드에서 예상하지 못한 예외가 났다(오류 기록에 남길 것, UI 스레드에서 부름).</summary>
        public event Action<Exception> UnexpectedError;

        /// <summary>실행 중인 매크로 수가 바뀌었다.</summary>
        public event Action ActiveChanged;

        public bool AnyActive => _runs.Count > 0 || _countdowns.Count > 0;
        public int ActiveCount => _runs.Count + _countdowns.Count;
        public IEnumerable<Macro> ActiveMacros => _runs.Keys.Concat(_countdowns.Keys);

        /// <summary>단축키로: 돌고 있으면 멈추고, 아니면 바로 시작한다.</summary>
        public void ToggleFromHotkey(Macro m)
        {
            if (m.IsActive) Stop(m);
            else Start(m, waitForModifierRelease: true);
        }

        /// <summary>창의 버튼으로: 돌고 있으면 멈추고, 아니면 delaySec초 뒤 시작한다.</summary>
        public void ToggleFromWindow(Macro m, int delaySec)
        {
            if (m.IsActive) { Stop(m); return; }
            if (delaySec <= 0) { Start(m, false); return; }

            m.Countdown = delaySec;
            m.State = RunState.CountingDown;
            var t = new DispatcherTimer(DispatcherPriority.Normal, _dispatcher) { Interval = TimeSpan.FromSeconds(1) };
            t.Tick += (s, e) =>
            {
                m.Countdown--;
                if (m.Countdown > 0) { Notify?.Invoke(m, $"{m.Countdown}초 뒤 '{m.Name}' 시작", true); return; }
                t.Stop();
                _countdowns.Remove(m);
                m.State = RunState.Idle;
                Start(m, false);
            };
            _countdowns[m] = t;
            t.Start();
            Notify?.Invoke(m, $"{delaySec}초 뒤 '{m.Name}' 시작 — 마우스를 옮겨 두세요", true);
            ActiveChanged?.Invoke();
        }

        public void Start(Macro m, bool waitForModifierRelease)
        {
            if (m == null || m.IsActive) return;
            if (m.Steps.Count == 0)
            {
                m.LastResult = "동작이 없어 시작하지 않았습니다";
                Notify?.Invoke(m, $"'{m.Name}'에 동작이 없습니다", false);
                return;
            }

            var run = new MacroRun(m, _sinkFactory(), waitForModifierRelease);
            run.Finished += r => _dispatcher.BeginInvoke(new Action(() => OnFinished(r)));
            _runs[m] = run;
            m.DoneCount = 0;
            m.LastResult = null;
            m.State = RunState.Running;
            SetTimerResolution(true);
            run.Start();
            if (!_poll.IsEnabled) _poll.Start();
            Notify?.Invoke(m, $"▶ {m.Name}", true);
            ActiveChanged?.Invoke();
        }

        public void Stop(Macro m)
        {
            if (m == null) return;
            if (_countdowns.TryGetValue(m, out var t))
            {
                t.Stop();
                _countdowns.Remove(m);
                m.State = RunState.Idle;
                m.LastResult = "시작 전에 그만둠";
                Notify?.Invoke(m, $"'{m.Name}' 시작을 그만뒀습니다", false);
                ActiveChanged?.Invoke();
            }
            if (_runs.TryGetValue(m, out var run)) run.Stop(); // 상태는 끝났다는 알림을 받고 고친다.
        }

        public void StopAll()
        {
            foreach (var m in _countdowns.Keys.ToList()) Stop(m);
            foreach (var run in _runs.Values.ToList()) run.Stop();
        }

        /// <summary>끝낼 때: 모두 멈추고 실행 스레드가 끝나기를 잠깐 기다린다.</summary>
        public void Shutdown(int waitMs = 1500)
        {
            StopAll();
            var deadline = DateTime.UtcNow.AddMilliseconds(waitMs);
            foreach (var run in _runs.Values.ToList())
            {
                int left = (int)Math.Max(0, (deadline - DateTime.UtcNow).TotalMilliseconds);
                run.WaitForExit(left);
            }
            _poll.Stop();
            SetTimerResolution(false);
        }

        private void OnFinished(MacroRun run)
        {
            var m = run.Source;
            if (_runs.TryGetValue(m, out var current) && current == run) _runs.Remove(m);
            m.DoneCount = run.Passes;
            m.State = RunState.Idle;

            string done = m.Steps.Count == 1 ? $"{run.Actions:N0}번 실행" : $"{run.Passes:N0}번 반복";
            string text;
            bool good = true;
            switch (run.EndReason)
            {
                case RunEnd.Completed: text = $"다 했습니다 · {done}"; break;
                case RunEnd.Stopped: text = $"멈춤 · {done}"; break;
                default:
                    text = $"오류로 멈춤 · {run.ErrorMessage}" + (run.UnexpectedError != null ? " (자세한 내용은 설정 폴더의 error.log)" : "");
                    good = false;
                    break;
            }
            if (run.SkippedOwnWindow > 0)
                text += $" · HotMacro 창 위라서 {run.SkippedOwnWindow:N0}번 건너뜀";
            if (run.SkippedOffScreen > 0)
                text += $" · 화면 밖 좌표라 {run.SkippedOffScreen:N0}번 건너뜀(모니터 구성이 바뀌었는지 보세요)";
            m.LastResult = text;
            Notify?.Invoke(m, (run.EndReason == RunEnd.Error ? "⚠ " : "■ ") + $"{m.Name} · " + text, good);

            if (_runs.Count == 0)
            {
                _poll.Stop();
                SetTimerResolution(false);
            }

            ActiveChanged?.Invoke();

            // 기록은 맨 끝에: 처리기가 던져도 위의 상태·결과 글·폴링 정리·알림은 이미 끝났다.
            if (run.UnexpectedError != null) UnexpectedError?.Invoke(run.UnexpectedError);
        }

        private void UpdateProgress()
        {
            foreach (var kv in _runs) kv.Key.DoneCount = kv.Key.Steps.Count == 1 ? kv.Value.Actions : kv.Value.Passes;
        }

        /// <summary>고해상도 대기 타이머가 없는 옛 윈도우에서만 timeBeginPeriod(1)을 켠다.</summary>
        private void SetTimerResolution(bool on)
        {
            if (!_needTimerResolution || on == _timerResolutionOn) return;
            if (on) NativeMethods.timeBeginPeriod(1);
            else NativeMethods.timeEndPeriod(1);
            _timerResolutionOn = on;
        }
    }
}
