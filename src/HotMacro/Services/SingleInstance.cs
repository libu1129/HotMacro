using System;
using System.Threading;

namespace HotMacro.Services
{
    /// <summary>
    /// 한 사용자 세션에 하나만 실행한다. 두 번째로 실행하면 첫 번째 창을 앞으로 불러오고 끝난다.
    /// </summary>
    public sealed class SingleInstance : IDisposable
    {
        private const string MutexName = @"Local\HotMacro.SingleInstance";
        private const string EventName = @"Local\HotMacro.Activate";

        private readonly Mutex _mutex;
        private readonly EventWaitHandle _activate;
        private RegisteredWaitHandle _registration;
        private bool _owned;

        private SingleInstance(Mutex mutex, EventWaitHandle activate, bool owned)
        {
            _mutex = mutex;
            _activate = activate;
            _owned = owned;
        }

        /// <summary>첫 번째 실행이면 true.</summary>
        public bool IsFirst => _owned;

        /// <summary>
        /// 자리를 잡는다. waitMs가 0보다 크면(관리자 권한으로 다시 시작할 때) 앞 실행이 끝나기를 그만큼 기다린다.
        /// </summary>
        public static SingleInstance Acquire(int waitMs)
        {
            Mutex mutex;
            try
            {
                mutex = new Mutex(false, MutexName);
            }
            catch (UnauthorizedAccessException)
            {
                // 관리자 권한으로 돌고 있는 앞 실행의 뮤텍스는 열 수 없다: 이미 실행 중으로 본다.
                return new SingleInstance(null, null, false);
            }

            bool owned;
            try
            {
                owned = mutex.WaitOne(Math.Max(0, waitMs));
            }
            catch (AbandonedMutexException)
            {
                owned = true; // 앞 실행이 비정상으로 끝났다.
            }

            EventWaitHandle activate = null;
            try
            {
                activate = new EventWaitHandle(false, EventResetMode.AutoReset, EventName);
            }
            catch (UnauthorizedAccessException)
            {
            }
            catch (WaitHandleCannotBeOpenedException)
            {
            }
            return new SingleInstance(mutex, activate, owned);
        }

        /// <summary>앞 실행에게 창을 보이라고 알린다. 알릴 수 없으면 false.</summary>
        public bool SignalFirstInstance()
        {
            if (_activate == null) return false;
            try { return _activate.Set(); }
            catch (Exception) { return false; }
        }

        /// <summary>다른 실행이 깨우면 onActivate를 (스레드 풀에서) 부른다.</summary>
        public void ListenForActivation(Action onActivate)
        {
            if (_activate == null || !_owned) return;
            _registration = ThreadPool.RegisterWaitForSingleObject(_activate, (s, timedOut) => onActivate(), null, Timeout.Infinite, false);
        }

        /// <summary>관리자 권한으로 다시 시작하기 직전에 자리를 비운다.</summary>
        public void Release()
        {
            _registration?.Unregister(null);
            _registration = null;
            if (_owned)
            {
                try { _mutex.ReleaseMutex(); } catch (ApplicationException) { }
                _owned = false;
            }
        }

        public void Dispose()
        {
            Release();
            _mutex?.Dispose();
            _activate?.Dispose();
        }
    }
}
