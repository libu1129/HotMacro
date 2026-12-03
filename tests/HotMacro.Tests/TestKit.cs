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

        public static void Eq<TV>(TV expected, TV actual, string what = "")
        {
            if (!EqualityComparer<TV>.Default.Equals(expected, actual))
                throw new Exception($"{what} 기대 <{expected}> 실제 <{actual}>");
        }

        public static void True(bool cond, string what)
        {
            if (!cond) throw new Exception(what);
        }

        public static void Throws<TE>(Action a, string what) where TE : Exception
        {
            try { a(); }
            catch (TE) { return; }
            throw new Exception(what + ": 예외가 나지 않음");
        }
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
        public int FailOnSendNumber = -1; // n번째 Send에서 실패(1부터)
        public int SendDelayMs;           // 보내는 데 걸리는 척하는 시간(겹침 시험용)
        public int MaxConcurrentSends;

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
