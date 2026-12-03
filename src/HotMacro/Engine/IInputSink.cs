using System;

namespace HotMacro.Engine
{
    /// <summary>입력을 실제로 보내는 곳. 시험에서는 가짜로 바꿔 끼운다.</summary>
    public interface IInputSink
    {
        /// <summary>지금 커서 위치(물리 픽셀). 읽지 못하면 false.</summary>
        bool TryGetCursor(out int x, out int y);

        /// <summary>묶음을 한 번에 보낸다. 보내지 못하면 InputException.</summary>
        void Send(InputBatch batch);

        /// <summary>그 자리에 이 프로그램의 창이 있는가(자기 창 클릭 막기).</summary>
        bool IsOwnWindowAt(int x, int y);

        /// <summary>지금 앞에 있는 창이 이 프로그램의 창인가(자기 창에 키 입력 막기).</summary>
        bool IsOwnWindowForeground();

        /// <summary>Ctrl·Alt·Shift·Win 중 하나라도 눌려 있는가.</summary>
        bool AnyModifierDown();

        /// <summary>그 자리(물리 픽셀)가 어느 모니터 안인가. 모니터를 빼는 등으로 구성이 바뀌면 정한 좌표가 밖이 될 수 있다.</summary>
        bool IsOnScreen(int x, int y);
    }

    /// <summary>입력을 보내지 못했다(화면 잠금, 보안 화면, 권한 등).</summary>
    public sealed class InputException : Exception
    {
        public InputException(string message, int win32Error = 0) : base(message)
        {
            Win32Error = win32Error;
        }

        public int Win32Error { get; }
    }
}
