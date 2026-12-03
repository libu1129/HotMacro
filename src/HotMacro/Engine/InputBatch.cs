using System.Collections.Generic;
using HotMacro.Model;

namespace HotMacro.Engine
{
    public enum InputActionKind { MoveTo, ButtonDown, ButtonUp, Wheel, KeyDown, KeyUp, Char }

    /// <summary>보낼 입력 하나. A·B는 종류에 따라 좌표·버튼·키·글자.</summary>
    public readonly struct InputAction
    {
        public InputAction(InputActionKind kind, int a, int b = 0)
        {
            Kind = kind;
            A = a;
            B = b;
        }

        public InputActionKind Kind { get; }
        public int A { get; }
        public int B { get; }

        public override string ToString()
        {
            switch (Kind)
            {
                case InputActionKind.MoveTo: return $"move({A},{B})";
                case InputActionKind.ButtonDown: return $"down({(ClickButton)A})";
                case InputActionKind.ButtonUp: return $"up({(ClickButton)A})";
                case InputActionKind.Wheel: return $"wheel({A})";
                case InputActionKind.KeyDown: return $"kd(0x{A:X2})";
                case InputActionKind.KeyUp: return $"ku(0x{A:X2})";
                case InputActionKind.Char: return $"char({(char)A})";
                default: return Kind.ToString();
            }
        }
    }

    /// <summary>
    /// 한 번에 보낼 입력 묶음. SendInput 한 번으로 보내므로 묶음 안의 입력은
    /// 사용자의 실제 마우스·키보드 입력과 섞이지 않는다.
    /// </summary>
    public sealed class InputBatch
    {
        public List<InputAction> Actions { get; } = new List<InputAction>(8);

        public int Count => Actions.Count;

        public InputBatch MoveTo(int x, int y) { Actions.Add(new InputAction(InputActionKind.MoveTo, x, y)); return this; }
        public InputBatch ButtonDown(ClickButton b) { Actions.Add(new InputAction(InputActionKind.ButtonDown, (int)b)); return this; }
        public InputBatch ButtonUp(ClickButton b) { Actions.Add(new InputAction(InputActionKind.ButtonUp, (int)b)); return this; }
        public InputBatch Wheel(int notches) { Actions.Add(new InputAction(InputActionKind.Wheel, notches)); return this; }
        public InputBatch KeyDown(int vk) { Actions.Add(new InputAction(InputActionKind.KeyDown, vk)); return this; }
        public InputBatch KeyUp(int vk) { Actions.Add(new InputAction(InputActionKind.KeyUp, vk)); return this; }
        /// <summary>글자 하나를 유니코드 입력으로 누르고 뗀다(B=0 누름, B=1 뗌).</summary>
        public InputBatch Char(char c)
        {
            Actions.Add(new InputAction(InputActionKind.Char, c, 0));
            Actions.Add(new InputAction(InputActionKind.Char, c, 1));
            return this;
        }

        public override string ToString() => string.Join(" ", Actions);
    }
}
