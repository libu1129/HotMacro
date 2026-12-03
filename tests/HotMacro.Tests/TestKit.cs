using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using HotMacro.Engine;

namespace HotMacro.Tests
{
    /// <summary>외부 패키지 없이 쓰는 작은 시험 도구.</summary>
    internal static class T
    {
        public static int Passed;
        public static int PassedOnRetry; // 시간 시험이 부하로 한 번 이상 흔들린 뒤 통과한 수
        public static readonly List<string> Failures = new List<string>();

        public static void Run(string name, Action body)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                body();
                Passed++;
                Console.WriteLine($"  ok   {name} ({sw.ElapsedMilliseconds}ms)");
            }
            catch (Exception ex)
            {
                Failures.Add(name + ": " + ex.Message);
                Console.WriteLine($"  FAIL {name}: {ex.Message}");
            }
        }

        /// <summary>
        /// 시간을 재는 시험: 다른 프로그램의 부하로 한 번 흔들릴 수 있어 실패하면 attempts번까지 다시 해 본다.
        /// 한 번이라도 통과하면 통과로 세되, 다시 한 사실과 앞선 실패를 남긴다(코드가 그 정밀도를 낼 수 있는지가 요점).
        /// 시험끼리 공유 상태를 남기지 않는 시험에만 쓴다.
        /// </summary>
        public static void RunTimed(string name, Action body, int attempts = 3)
        {
            var sw = Stopwatch.StartNew();
            var earlier = new List<string>();
            for (int i = 1; i <= attempts; i++)
            {
                try
                {
                    body();
                    Passed++;
                    if (earlier.Count > 0) PassedOnRetry++;
                    string note = earlier.Count == 0 ? "" : $" · {i}번째에 통과(앞선 실패: {string.Join(" / ", earlier)})";
                    Console.WriteLine($"  ok   {name} ({sw.ElapsedMilliseconds}ms){note}");
                    return;
                }
                catch (CheckFailed ex)
                {
                    // 판정(시간)이 어긋난 것만 다시 해 본다. 제품 쪽 예외(널 참조 등)는 바로 실패로 센다.
                    earlier.Add(ex.Message);
                    if (i < attempts) Thread.Sleep(300);
                }
                catch (Exception ex)
                {
                    Failures.Add(name + ": " + ex.Message);
                    Console.WriteLine($"  FAIL {name}: {ex.Message}");
                    return;
                }
            }
            Failures.Add(name + ": " + string.Join(" / ", earlier));
            Console.WriteLine($"  FAIL {name}: {attempts}번 모두 실패: {string.Join(" / ", earlier)}");
        }

        public static void Eq<TV>(TV expected, TV actual, string what = "")
        {
            if (!EqualityComparer<TV>.Default.Equals(expected, actual))
                throw new CheckFailed($"{what} 기대 <{expected}> 실제 <{actual}>");
        }

        public static void True(bool cond, string what)
        {
            if (!cond) throw new CheckFailed(what);
        }

        public static void Throws<TE>(Action a, string what) where TE : Exception
        {
            try { a(); }
            catch (TE) { return; }
            throw new CheckFailed(what + ": 예외가 나지 않음");
        }
    }

    /// <summary>시험의 판정이 어긋났다(제품 쪽 예외와 가르려고 따로 둔다).</summary>
    internal sealed class CheckFailed : Exception
    {
        public CheckFailed(string message) : base(message) { }
    }

    /// <summary>보낸 입력을 시각과 함께 적는 가짜 입력 장치.</summary>
    internal sealed class FakeSink : IInputSink
    {
        private readonly object _lock = new object();
        private int _inSend;

        public readonly List<(double ms, InputBatch batch)> Sent = new List<(double, InputBatch)>();
        public readonly Stopwatch Clock = Stopwatch.StartNew();
        public int CursorX = 10;
        public int CursorY = 20;
        public bool CursorReadable = true;
        public Func<int, int, bool> OwnWindowAt = (x, y) => false;
        public bool OwnForeground;
        public Func<bool> ModifiersDown = () => false;
        public Func<int, int, bool> OnScreen = (x, y) => true;
        public int FailOnSendNumber = -1; // n번째 Send에서 실패(1부터)
        public Exception ThrowOnSend; // 있으면 Send가 이 예외를 던짐(예상하지 못한 오류 흉내)
        public int SendDelayMs;           // 보내는 데 걸리는 척하는 시간(겹침 시험용)
        public int MaxConcurrentSends;

        public bool IsOnScreen(int x, int y) => OnScreen(x, y);

        /// <summary>실행 중에도 안전하게: 이 묶음을 보낸 적이 있나.</summary>
        public bool HasSent(string batch)
        {
            lock (_lock) return Sent.Any(x => x.batch.ToString() == batch);
        }

        public bool TryGetCursor(out int x, out int y)
        {
            lock (_lock) { x = CursorX; y = CursorY; }
            return CursorReadable;
        }

        public void Send(InputBatch batch)
        {
            int now = Interlocked.Increment(ref _inSend);
            try
            {
                lock (_lock) MaxConcurrentSends = Math.Max(MaxConcurrentSends, now);
                if (SendDelayMs > 0) Thread.Sleep(SendDelayMs);
                lock (_lock)
                {
                    if (FailOnSendNumber > 0 && Sent.Count + 1 == FailOnSendNumber)
                        throw new InputException("가짜 실패", 5);
                    if (ThrowOnSend != null) throw ThrowOnSend;
                    Sent.Add((Clock.Elapsed.TotalMilliseconds, batch));
                    foreach (var a in batch.Actions)
                        if (a.Kind == InputActionKind.MoveTo) { CursorX = a.A; CursorY = a.B; }
                }
            }
            finally
            {
                Interlocked.Decrement(ref _inSend);
            }
        }

        public bool IsOwnWindowAt(int x, int y) => OwnWindowAt(x, y);
        public bool IsOwnWindowForeground() => OwnForeground;
        public bool AnyModifierDown() => ModifiersDown();

        public List<string> Batches()
        {
            lock (_lock) return Sent.Select(s => s.batch.ToString()).ToList();
        }

        public List<double> Times()
        {
            lock (_lock) return Sent.Select(s => s.ms).ToList();
        }

        public string All()
        {
            lock (_lock) return string.Join(" | ", Sent.Select(s => s.batch.ToString()));
        }
    }
}
