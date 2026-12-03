using System;
using System.Threading;
using HotMacro.Native;

namespace HotMacro.Services
{
    /// <summary>
    /// 한 사용자 세션에 하나만 실행한다. 두 번째로 실행하면 첫 번째 창을 앞으로 불러오고 끝난다.
    /// </summary>
    public sealed class SingleInstance : IDisposable
    {
        private const string MutexName = @"Local\HotMacro.SingleInstance";
        private const string EventName = @"Local\HotMacro.Activate";
        private const string ActivatedName = @"Local\HotMacro.Activated";
        private const int AckWaitMs = 2000;

        private readonly Mutex _mutex;
        private readonly EventWaitHandle _activate;
        private readonly EventWaitHandle _activated; // 앞 실행이 창을 앞으로 가져온 뒤 켠다
        private RegisteredWaitHandle _registration;
        private bool _owned;

        private SingleInstance(Mutex mutex, EventWaitHandle activate, EventWaitHandle activated, bool owned)
        {
            _mutex = mutex;
            _activate = activate;
            _activated = activated;
            _owned = owned;
        }

        /// <summary>첫 번째 실행이면 true.</summary>
        public bool IsFirst => _owned;

        /// <summary>
        /// 자리를 잡는다. waitMs가 0보다 크면(관리자 권한으로 다시 시작하거나 업데이트한 뒤) 앞 실행이 끝나기를 그만큼 기다린다.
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
                return new SingleInstance(null, null, null, false);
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

            return new SingleInstance(mutex, OpenEvent(EventName), OpenEvent(ActivatedName), owned);
        }

        private static EventWaitHandle OpenEvent(string name)
        {
            try
            {
                return new EventWaitHandle(false, EventResetMode.AutoReset, name);
            }
            catch (UnauthorizedAccessException)
            {
                return null; // 관리자 권한으로 돈 앞 실행이 만든 것
            }
            catch (WaitHandleCannotBeOpenedException)
            {
                return null;
            }
        }

        /// <summary>
        /// 앞 실행에게 창을 보이라고 알린다. 알릴 수 없으면 false.
        /// 윈도우는 뒤에 있던 프로그램이 스스로 앞 창이 되는 것을 막으므로, 탐색기 등에서 막 실행돼 앞 창을 정할 수 있는
        /// 이 두 번째 실행이 먼저 그 권한을 넘긴다(AllowSetForegroundWindow, 실패해도 알리기는 한다).
        /// </summary>
        public bool SignalFirstInstance()
        {
            if (_activate == null) return false;
            NativeMethods.AllowSetForegroundWindow(NativeMethods.ASFW_ANY);
            try { _activated?.Reset(); } catch (ObjectDisposedException) { }
            bool ok;
            try { ok = _activate.Set(); }
            catch (Exception) { return false; }
            // 넘긴 권한이 이 실행이 끝난 뒤에도 남는지는 문서에 없으므로, 앞 실행이 창을 앞으로 가져올 때까지(길어도 2초) 살아 있는다.
            if (ok && _activated != null)
            {
                try { _activated.WaitOne(AckWaitMs); } catch (AbandonedMutexException) { } catch (ObjectDisposedException) { }
            }
            return ok;
        }

        /// <summary>앞 실행 쪽: 창을 앞으로 가져왔다고 기다리는 두 번째 실행에게 알린다.</summary>
        public void AcknowledgeActivation()
        {
            try { _activated?.Set(); } catch (ObjectDisposedException) { }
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
            _activated?.Dispose();
        }
    }
}
