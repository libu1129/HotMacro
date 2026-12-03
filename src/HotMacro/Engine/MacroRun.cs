using System;
using System.Collections.Generic;
using System.Threading;
using HotMacro.Model;

namespace HotMacro.Engine
{
    public enum RunEnd { Completed, Stopped, Error }

    /// <summary>
    /// 매크로 한 번의 실행. 전용 스레드에서 단계를 차례로 보내고, 끝나면 Finished를 (그 스레드에서) 알린다.
    /// 실행은 시작 순간의 사본으로 하므로 실행 중에 편집해도 영향이 없다.
    /// </summary>
    public sealed class MacroRun
    {
        /// <summary>여러 매크로가 동시에 돌 때 한 단계(이동·누름·뗌·되돌리기)가 섞이지 않게 하는 문.</summary>
        internal static readonly SemaphoreSlim InputGate = new SemaphoreSlim(1, 1);

        private const int TextChunk = 32;
        private const int ModifierWaitMs = 2000;
        private static readonly int[] ModVks = { 0x11, 0x12, 0x10, 0x5B }; // Ctrl Alt Shift Win

        private readonly Macro _snap;
        private readonly IInputSink _sink;
        private readonly bool _waitForModifierRelease;
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly HashSet<ClickButton> _downButtons = new HashSet<ClickButton>();
        private readonly HashSet<int> _downKeys = new HashSet<int>();
        private readonly ManualResetEventSlim _done = new ManualResetEventSlim(false);
        private Thread _thread;
        private long _passes;
        private long _actions;
        private int _skippedOwnWindow;
        private int _skippedOffScreen;
        private int _startX;
        private int _startY;
        private long _sentAt; // 이번 단계에서 처음 입력을 보낸 시각(0이면 아직)

        public MacroRun(Macro source, IInputSink sink, bool waitForModifierRelease)
        {
            Source = source ?? throw new ArgumentNullException(nameof(source));
            _snap = source.CloneForRun();
            _sink = sink ?? throw new ArgumentNullException(nameof(sink));
            _waitForModifierRelease = waitForModifierRelease;
        }

        /// <summary>화면의 원본 매크로(상태 표시용).</summary>
        public Macro Source { get; }

        /// <summary>끝났다. 실행 스레드에서 불린다.</summary>
        public event Action<MacroRun> Finished;

        public long Passes => Interlocked.Read(ref _passes);
        public long Actions => Interlocked.Read(ref _actions);
        public int SkippedOwnWindow => Volatile.Read(ref _skippedOwnWindow);
        public int SkippedOffScreen => Volatile.Read(ref _skippedOffScreen);
        public RunEnd EndReason { get; private set; }
        public string ErrorMessage { get; private set; }
        /// <summary>예상하지 못한 예외(입력 실패·멈춤이 아닌 것). 오류 기록에 남길 것.</summary>
        public Exception UnexpectedError { get; private set; }
        public bool IsFinished => _done.IsSet;

        public void Start()
        {
            _thread = new Thread(Run)
            {
                IsBackground = true,
                Name = "HotMacro 실행: " + _snap.Name,
                Priority = ThreadPriority.AboveNormal,
            };
            _thread.Start();
        }

        public void Stop() => _cts.Cancel();

        public bool WaitForExit(int timeoutMs) => _done.Wait(timeoutMs);

        private void Run()
        {
            var ct = _cts.Token;
            try
            {
                if (_snap.Steps.Count == 0) throw new InputException("동작이 없습니다. 동작을 하나 이상 더하세요.");

                if (_waitForModifierRelease) WaitModifiersReleased(ct);

                if (_snap.NeedsStartPoint && !_sink.TryGetCursor(out _startX, out _startY))
                    throw new InputException("커서 위치를 읽지 못했습니다.");

                using (var waiter = new PreciseWaiter())
                {
                    long next = PreciseWaiter.Now;
                    long passes = 0;
                    bool infinite = _snap.Repeat == RepeatMode.UntilStopped;
                    int count = _snap.RepeatCount;

                    while (infinite || passes < count)
                    {
                        for (int i = 0; i < _snap.Steps.Count; i++)
                        {
                            if (!waiter.WaitUntil(next, ct)) { EndReason = RunEnd.Stopped; return; }

                            var step = _snap.Steps[i];
                            long started = PreciseWaiter.Now;
                            _sentAt = 0;
                            Execute(step, waiter, ct);
                            Interlocked.Increment(ref _actions);

                            bool lastOfAll = !infinite && passes == count - 1 && i == _snap.Steps.Count - 1;
                            if (lastOfAll) break;

                            // 평소에는 '정해 둔 시각 + 간격'으로 잡아 오차가 쌓이지 않게 한다.
                            // 다른 매크로가 문을 쥐었거나 해서 간격의 1/4 넘게 늦게 보냈으면, 밀린 만큼을 몰아 메우지 않고
                            // 실제로 보낸 시각부터 다시 잰다(클릭이 붙어 나가지 않게).
                            // 동작 자체(누름·긴 글자)가 간격보다 오래 걸렸으면 끝나자마자 다음으로 간다.
                            int delay = step.DelayMs ?? _snap.IntervalMs;
                            long target = next;
                            long basis = _sentAt != 0 ? _sentAt : started;
                            bool late = basis - target > (long)(delay * PreciseWaiter.TicksPerMs / 4);
                            next = PreciseWaiter.AddMs(late ? basis : target, delay);
                            long now = PreciseWaiter.Now;
                            if (next < now) next = now;
                        }
                        passes++;
                        Interlocked.Exchange(ref _passes, passes);
                    }
                }
                EndReason = ct.IsCancellationRequested ? RunEnd.Stopped : RunEnd.Completed;
            }
            catch (OperationCanceledException)
            {
                EndReason = RunEnd.Stopped;
            }
            catch (InputException ex)
            {
                EndReason = RunEnd.Error;
                ErrorMessage = ex.Message;
            }
            catch (Exception ex)
            {
                EndReason = RunEnd.Error;
                UnexpectedError = ex;
                ErrorMessage = "예상하지 못한 오류: " + ex.Message;
            }
            finally
            {
                ReleaseAll();
                _done.Set();
                try { Finished?.Invoke(this); } catch { /* 알림 실패가 실행 스레드를 죽이지 않게 */ }
            }
        }

        private void WaitModifiersReleased(CancellationToken ct)
        {
            // 단축키(Ctrl+F6 등)를 누른 손가락이 아직 수식키 위에 있으면 첫 클릭이 Ctrl+클릭이 된다.
            long until = PreciseWaiter.AddMs(PreciseWaiter.Now, ModifierWaitMs);
            while (_sink.AnyModifierDown() && PreciseWaiter.Now < until)
            {
                if (ct.WaitHandle.WaitOne(10)) throw new OperationCanceledException(ct);
            }
        }

        private void Execute(MacroStep step, PreciseWaiter waiter, CancellationToken ct)
        {
            switch (step.Kind)
            {
                case StepKind.Click: DoClick(step, waiter, ct); break;
                case StepKind.Move: DoMove(step, ct); break;
                case StepKind.Wheel: DoWheel(step, ct); break;
                case StepKind.Key: DoKey(step, waiter, ct); break;
                case StepKind.Text: DoText(step, ct); break;
            }
        }

        private bool TryTarget(MacroStep step, out int x, out int y)
        {
            switch (step.Position)
            {
                case PositionMode.Fixed: x = step.X; y = step.Y; return true;
                case PositionMode.StartPoint: x = _startX; y = _startY; return true;
                default: x = y = 0; return false;
            }
        }

        /// <summary>
        /// 정한 자리가 어느 모니터에도 없으면 건너뛴다. 그대로 보내면 윈도우가 화면 가장자리로 눌러 붙여
        /// 엉뚱한 곳(창 닫기 단추 등)을 누르게 된다.
        /// </summary>
        private bool OffScreen(bool hasTarget, int tx, int ty)
        {
            if (!hasTarget || _sink.IsOnScreen(tx, ty)) return false;
            Interlocked.Increment(ref _skippedOffScreen);
            return true;
        }

        /// <summary>클릭할 곳이 이 프로그램의 창이면 건너뛴다(자기 버튼을 계속 누르는 사고 방지).</summary>
        private bool LandsOnOwnWindow(bool hasTarget, int tx, int ty)
        {
            int x = tx, y = ty;
            if (!hasTarget && !_sink.TryGetCursor(out x, out y)) return false;
            if (!_sink.IsOwnWindowAt(x, y)) return false;
            Interlocked.Increment(ref _skippedOwnWindow);
            return true;
        }

        private void DoClick(MacroStep step, PreciseWaiter waiter, CancellationToken ct)
        {
            bool hasTarget = TryTarget(step, out int tx, out int ty);
            if (OffScreen(hasTarget, tx, ty)) return;
            if (LandsOnOwnWindow(hasTarget, tx, ty)) return;

            var button = step.Button;

            Enter(ct);
            try
            {
                int ox = 0, oy = 0;
                bool goBack = hasTarget && step.ReturnCursor && _sink.TryGetCursor(out ox, out oy);
                if (step.HoldMs <= 0)
                {
                    var b = new InputBatch();
                    if (hasTarget) b.MoveTo(tx, ty);
                    for (int i = 0; i < step.ClickCount; i++) b.ButtonDown(button).ButtonUp(button);
                    if (goBack) b.MoveTo(ox, oy);
                    _sink.Send(b);
                    return;
                }

                for (int i = 0; i < step.ClickCount; i++)
                {
                    var down = new InputBatch();
                    if (hasTarget && i == 0) down.MoveTo(tx, ty);
                    down.ButtonDown(button);
                    _sink.Send(down);
                    _downButtons.Add(button);

                    bool finished = waiter.Wait(step.HoldMs, ct);

                    var up = new InputBatch().ButtonUp(button);
                    if (goBack && (i == step.ClickCount - 1 || !finished)) up.MoveTo(ox, oy);
                    _sink.Send(up);
                    _downButtons.Remove(button);
                    if (!finished) throw new OperationCanceledException(ct);
                }
            }
            finally
            {
                InputGate.Release();
            }
        }

        private void DoMove(MacroStep step, CancellationToken ct)
        {
            if (!TryTarget(step, out int tx, out int ty)) return;
            if (OffScreen(true, tx, ty)) return;
            Enter(ct);
            try { _sink.Send(new InputBatch().MoveTo(tx, ty)); }
            finally { InputGate.Release(); }
        }

        private void DoWheel(MacroStep step, CancellationToken ct)
        {
            bool hasTarget = TryTarget(step, out int tx, out int ty);
            if (OffScreen(hasTarget, tx, ty)) return;
            if (LandsOnOwnWindow(hasTarget, tx, ty)) return;

            Enter(ct);
            try
            {
                int ox = 0, oy = 0;
                bool goBack = hasTarget && step.ReturnCursor && _sink.TryGetCursor(out ox, out oy);
                var b = new InputBatch();
                if (hasTarget) b.MoveTo(tx, ty);
                b.Wheel(step.WheelNotches);
                if (goBack) b.MoveTo(ox, oy);
                _sink.Send(b);
            }
            finally { InputGate.Release(); }
        }

        private void DoKey(MacroStep step, PreciseWaiter waiter, CancellationToken ct)
        {
            var key = step.Key;
            if (key.IsEmpty) return;
            if (_sink.IsOwnWindowForeground()) { Interlocked.Increment(ref _skippedOwnWindow); return; }

            var mods = new List<int>(4);
            if (key.Has(KeyMods.Ctrl)) mods.Add(ModVks[0]);
            if (key.Has(KeyMods.Alt)) mods.Add(ModVks[1]);
            if (key.Has(KeyMods.Shift)) mods.Add(ModVks[2]);
            if (key.Has(KeyMods.Win)) mods.Add(ModVks[3]);

            Enter(ct);
            bool gateHeld = true;
            try
            {
                var down = new InputBatch();
                foreach (int m in mods) down.KeyDown(m);
                down.KeyDown(key.Vk);

                if (step.HoldMs <= 0)
                {
                    down.KeyUp(key.Vk);
                    for (int i = mods.Count - 1; i >= 0; i--) down.KeyUp(mods[i]);
                    _sink.Send(down);
                    return;
                }

                _sink.Send(down);
                foreach (int m in mods) _downKeys.Add(m);
                _downKeys.Add(key.Vk);

                // 보통 키(W 등)를 누르고 있는 동안에는 문을 놓아 다른 매크로가 계속 돌게 한다(사람이 W를 누른 채 클릭하듯).
                // Ctrl·Alt·Shift·Win이 들면 다른 매크로의 키 조합이 그 수식키를 풀거나 그 입력에 수식키가 섞이므로,
                // 마우스 누르고 있기(끌기가 되지 않게)와 함께 문을 계속 쥔다.
                bool shareGate = mods.Count == 0 && !KeyNames.IsModifierVk(key.Vk);
                if (shareGate)
                {
                    InputGate.Release();
                    gateHeld = false;
                }

                bool finished = waiter.Wait(step.HoldMs, ct);

                // 떼기는 다른 매크로의 한 단계 사이에 끼지 않게 문을 잠깐(0.2초) 기다린다. 멈출 때는 기다리지 않고 바로 뗀다.
                if (!gateHeld && finished)
                {
                    try { gateHeld = InputGate.Wait(200, ct); }
                    catch (OperationCanceledException) { finished = false; }
                }
                var up = new InputBatch().KeyUp(key.Vk);
                for (int i = mods.Count - 1; i >= 0; i--) up.KeyUp(mods[i]);
                _sink.Send(up);
                _downKeys.Clear(); // 보내기에 실패하면 남겨 두어 ReleaseAll이 다시 뗀다(눌린 채 남지 않게)
                if (!finished) throw new OperationCanceledException(ct);
            }
            finally
            {
                if (gateHeld) InputGate.Release();
            }
        }

        private void DoText(MacroStep step, CancellationToken ct)
        {
            string text = step.Text;
            if (string.IsNullOrEmpty(text)) return;
            if (_sink.IsOwnWindowForeground()) { Interlocked.Increment(ref _skippedOwnWindow); return; }

            int i = 0;
            while (i < text.Length)
            {
                ct.ThrowIfCancellationRequested();
                var b = new InputBatch();
                int units = 0;
                while (i < text.Length && units < TextChunk)
                {
                    char c = text[i];
                    if (c == '\r')
                    {
                        b.KeyDown(0x0D).KeyUp(0x0D);
                        if (i + 1 < text.Length && text[i + 1] == '\n') i++;
                    }
                    else if (c == '\n') b.KeyDown(0x0D).KeyUp(0x0D);
                    else if (c == '\t') b.KeyDown(0x09).KeyUp(0x09);
                    else
                    {
                        b.Char(c);
                        // 서로게이트 쌍은 한 묶음에 함께 넣는다.
                        if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                            b.Char(text[++i]);
                    }
                    i++;
                    units++;
                }
                Enter(ct);
                try { _sink.Send(b); }
                finally { InputGate.Release(); }
            }
        }

        /// <summary>문을 얻고, 이번 단계의 첫 보내기 시각을 적는다(다음 간격의 기준).</summary>
        private void Enter(CancellationToken ct)
        {
            InputGate.Wait(ct);
            if (_sentAt == 0) _sentAt = PreciseWaiter.Now;
        }

        /// <summary>눌러 둔 채 끝난 버튼·키를 모두 뗀다(멈춤·오류 때 키가 눌린 채 남지 않게).</summary>
        private void ReleaseAll()
        {
            if (_downButtons.Count == 0 && _downKeys.Count == 0) return;
            var b = new InputBatch();
            foreach (var btn in _downButtons) b.ButtonUp(btn);
            foreach (int vk in _downKeys) b.KeyUp(vk);
            // 다른 매크로의 한 단계 사이에 끼어들지 않게 문을 잠깐 기다린다(못 얻어도 떼기는 보낸다).
            bool entered = InputGate.Wait(500);
            try { _sink.Send(b); } catch { /* 보내지 못해도 더 할 수 있는 일이 없다 */ }
            finally { if (entered) InputGate.Release(); }
            _downButtons.Clear();
            _downKeys.Clear();
        }
    }
}
