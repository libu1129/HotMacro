namespace HotMacro.Model
{
    /// <summary>단계 종류.</summary>
    public enum StepKind { Click, Move, Key, Text, Wheel }

    /// <summary>누를 마우스 버튼(왼손잡이 설정과 무관하게 '주 버튼=왼쪽'으로 본다).</summary>
    public enum ClickButton { Left, Right, Middle }

    /// <summary>클릭·이동·휠을 어디서 할지.</summary>
    public enum PositionMode
    {
        /// <summary>그때그때의 커서 위치.</summary>
        Current,
        /// <summary>매크로를 시작한 순간의 커서 위치(원본의 Freeze Pointer).</summary>
        StartPoint,
        /// <summary>저장해 둔 화면 좌표(물리 픽셀).</summary>
        Fixed,
    }

    /// <summary>반복 방식.</summary>
    public enum RepeatMode { UntilStopped, Count }
}
