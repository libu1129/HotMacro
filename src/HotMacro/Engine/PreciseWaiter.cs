using System;
using System.Diagnostics;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using HotMacro.Native;

namespace HotMacro.Engine
{
    /// <summary>
    /// 정해진 시각까지 정밀하게 기다린다. 고해상도 대기 타이머(윈도우 10 1803 이상)로 대부분을 자고,
    /// 마지막 1ms 미만만 돌며 맞춘다. 취소되면 즉시 false.
    /// </summary>
    public sealed class PreciseWaiter : IDisposable
    {
        public static readonly double TicksPerMs = Stopwatch.Frequency / 1000.0;

        private readonly TimerWaitHandle _timer;
        private readonly double _spinMs;

        public PreciseWaiter()
        {
            IntPtr h = NativeMethods.CreateWaitableTimerExW(IntPtr.Zero, null,
                NativeMethods.CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, NativeMethods.TIMER_ALL_ACCESS);
            if (h != IntPtr.Zero)
            {
                IsHighResolution = true;
                _spinMs = 1.0;
            }
            else
            {
                // 고해상도 타이머가 없는 옛 윈도우: 보통 타이머. 정밀도는 timeBeginPeriod(1)에 기댄다.
                h = NativeMethods.CreateWaitableTimerExW(IntPtr.Zero, null, 0, NativeMethods.TIMER_ALL_ACCESS);
                if (h == IntPtr.Zero) throw new InvalidOperationException("대기 타이머를 만들지 못했습니다.");
                _spinMs = 2.0;
            }
            _timer = new TimerWaitHandle(h);
        }

        public bool IsHighResolution { get; }

        public static long Now => Stopwatch.GetTimestamp();

        public static long AddMs(long ticks, double ms) => ticks + (long)(ms * TicksPerMs);

        /// <summary>target(Stopwatch 눈금)까지 기다린다. 취소되면 false.</summary>
        public bool WaitUntil(long target, CancellationToken ct)
        {
            var handles = new WaitHandle[] { _timer, ct.WaitHandle };
            while (true)
            {
                if (ct.IsCancellationRequested) return false;
                long remain = target - Stopwatch.GetTimestamp();
                if (remain <= 0) return true;
                double remainMs = remain / TicksPerMs;
                if (remainMs > _spinMs)
                {
                    double sleepMs = remainMs - _spinMs * 0.6;
                    long due = -(long)(sleepMs * 10_000); // 100ns 단위, 음수는 상대 시간
                    if (!NativeMethods.SetWaitableTimer(_timer.SafeWaitHandle, ref due, 0, IntPtr.Zero, IntPtr.Zero, false))
                    {
                        // 타이머가 실패하면 보통 대기로.
                        if (ct.WaitHandle.WaitOne(TimeSpan.FromMilliseconds(Math.Max(0, sleepMs - 1)))) return false;
                        continue;
                    }
                    if (WaitHandle.WaitAny(handles) == 1) return false;
                }
                else if (remainMs > 0.3)
                {
                    Thread.Yield(); // 같은 코어의 다른 스레드(화면 등)에 양보하며 돈다
                }
                else
                {
                    Thread.SpinWait(20);
                }
            }
        }

        /// <summary>ms만큼 기다린다. 취소되면 false.</summary>
        public bool Wait(double ms, CancellationToken ct) => WaitUntil(AddMs(Now, ms), ct);

        public void Dispose() => _timer.Dispose();

        private sealed class TimerWaitHandle : WaitHandle
        {
            public TimerWaitHandle(IntPtr handle)
            {
                SafeWaitHandle = new SafeWaitHandle(handle, true);
            }
        }
    }
}
