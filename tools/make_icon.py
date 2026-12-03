"""앱 아이콘(Assets/HotMacro.ico)을 만든다. 파이썬 + Pillow.

    python tools/make_icon.py
"""
from pathlib import Path
from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parent.parent
OUT = ROOT / "src" / "HotMacro" / "Assets" / "HotMacro.ico"
S = 1024  # 크게 그린 뒤 줄인다


def draw(size: int) -> Image.Image:
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    # 둥근 사각 바탕(파랑)
    d.rounded_rectangle((40, 40, S - 40, S - 40), radius=200, fill=(37, 99, 235, 255))
    # 클릭 물결(노랑 고리 두 개)
    cx, cy = 360, 360
    for r, w in ((230, 46), (130, 46)):
        d.ellipse((cx - r, cy - r, cx + r, cy + r), outline=(253, 224, 71, 255), width=w)
    # 마우스 커서(흰 화살표, 짙은 테두리)
    arrow = [(360, 360), (360, 860), (480, 740), (570, 930), (660, 890), (575, 705), (740, 705)]
    d.polygon(arrow, fill=(255, 255, 255, 255), outline=(30, 41, 59, 255))
    d.line(arrow + [arrow[0]], fill=(30, 41, 59, 255), width=28, joint="curve")
    return img.resize((size, size), Image.LANCZOS)


def main() -> None:
    sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
    base = draw(256)
    OUT.parent.mkdir(parents=True, exist_ok=True)
    base.save(OUT, format="ICO", sizes=[(s, s) for s in sizes])
    print(OUT, OUT.stat().st_size, "bytes")


if __name__ == "__main__":
    main()
