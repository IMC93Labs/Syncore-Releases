"""Generate the sharp, silent SYNCORE startup visuals used by LibVLC."""
from __future__ import annotations

import argparse
import math
import subprocess
from pathlib import Path

from PIL import Image, ImageDraw, ImageFilter, ImageFont


WIDTH, HEIGHT, FPS = 1920, 1080, 60
BACKGROUND = (8, 11, 16)
LIME = (183, 245, 42)


def tracked(draw: ImageDraw.ImageDraw, position: tuple[float, float], text: str,
            font: ImageFont.FreeTypeFont, fill: tuple[int, int, int, int], spacing: int) -> None:
    x, y = position
    for character in text:
        draw.text((round(x), round(y)), character, font=font, fill=fill, stroke_width=0)
        x += draw.textlength(character, font=font) + spacing


def tracked_width(draw: ImageDraw.ImageDraw, text: str, font: ImageFont.FreeTypeFont, spacing: int) -> float:
    return sum(draw.textlength(character, font=font) for character in text) + spacing * (len(text) - 1)


def ease_out(value: float) -> float:
    return 1 - (1 - max(0.0, min(1.0, value))) ** 3


def make_lockup(symbol_path: Path, font_path: Path) -> Image.Image:
    layer = Image.new("RGBA", (WIDTH, HEIGHT))
    symbol = Image.open(symbol_path).convert("RGBA")
    bounds = symbol.getbbox()
    if bounds:
        symbol = symbol.crop(bounds)
    symbol.thumbnail((310, 310), Image.Resampling.LANCZOS)
    layer.alpha_composite(symbol, ((WIDTH - symbol.width) // 2, 190))

    draw = ImageDraw.Draw(layer)
    title_font = ImageFont.truetype(str(font_path), 112)
    subtitle_font = ImageFont.truetype(str(font_path), 31)
    title, subtitle = "SYNCORE", "ALL YOUR GAMES  //  SYNC"
    title_width = tracked_width(draw, title, title_font, 22)
    subtitle_width = tracked_width(draw, subtitle, subtitle_font, 10)
    tracked(draw, ((WIDTH - title_width) / 2, 535), title, title_font, (244, 247, 242, 255), 22)
    tracked(draw, ((WIDTH - subtitle_width) / 2, 690), subtitle, subtitle_font, (177, 185, 180, 255), 10)
    return layer


def render_frame(lockup: Image.Image, index: int, frames: int, reduced: bool) -> Image.Image:
    progress = index / max(1, frames - 1)
    reveal = ease_out(progress / (0.24 if reduced else 0.32))
    background = Image.new("RGB", (WIDTH, HEIGHT), BACKGROUND)
    ambience = Image.new("RGBA", (WIDTH, HEIGHT))
    glow = Image.new("L", (WIDTH, HEIGHT))
    glow_draw = ImageDraw.Draw(glow)
    pulse = 0.78 + 0.10 * math.sin(progress * math.pi)
    glow_draw.ellipse((470, 105, 1450, 965), fill=round(78 * pulse))
    glow = glow.filter(ImageFilter.GaussianBlur(180))
    ambience.paste((39, 72, 26, 255), (0, 0, WIDTH, HEIGHT), glow)
    background = Image.alpha_composite(background.convert("RGBA"), ambience)

    scale = 0.985 + 0.015 * reveal
    presentation = lockup.resize((round(WIDTH * scale), round(HEIGHT * scale)), Image.Resampling.LANCZOS)
    alpha = presentation.getchannel("A").point(lambda value: round(value * reveal))
    presentation.putalpha(alpha)
    x = (WIDTH - presentation.width) // 2
    y = (HEIGHT - presentation.height) // 2 + round((1 - reveal) * 18)

    bloom = presentation.filter(ImageFilter.GaussianBlur(18))
    bloom_alpha = bloom.getchannel("A").point(lambda value: round(value * 0.16))
    bloom.putalpha(bloom_alpha)
    background.alpha_composite(bloom, (x, y))
    background.alpha_composite(presentation, (x, y))

    if not reduced:
        sweep = ease_out(max(0.0, min(1.0, (progress - 0.34) / 0.38)))
        line_width = round(640 * sweep)
        if line_width:
            overlay = Image.new("RGBA", (WIDTH, HEIGHT))
            line_x = (WIDTH - 640) // 2
            ImageDraw.Draw(overlay).rounded_rectangle((line_x, 770, line_x + line_width, 773), 2, fill=(*LIME, 185))
            halo = overlay.filter(ImageFilter.GaussianBlur(12))
            background = Image.alpha_composite(background, halo)
            background = Image.alpha_composite(background, overlay)
    return background.convert("RGB")


def encode(ffmpeg: Path, output: Path, symbol: Path, font: Path, duration: float, reduced: bool) -> None:
    frames = round(duration * FPS)
    temporary = output.with_suffix(".tmp.mp4")
    command = [str(ffmpeg), "-y", "-f", "rawvideo", "-pix_fmt", "rgb24", "-s:v", f"{WIDTH}x{HEIGHT}",
               "-r", str(FPS), "-i", "-", "-an", "-c:v", "libx264", "-preset", "slow", "-crf", "10",
               "-profile:v", "high", "-level", "4.2", "-pix_fmt", "yuv420p", "-movflags", "+faststart", str(temporary)]
    process = subprocess.Popen(command, stdin=subprocess.PIPE)
    assert process.stdin is not None
    lockup = make_lockup(symbol, font)
    try:
        for index in range(frames):
            process.stdin.write(render_frame(lockup, index, frames, reduced).tobytes())
    finally:
        process.stdin.close()
    if process.wait() != 0:
        raise RuntimeError("FFmpeg could not encode the SYNCORE intro")
    temporary.replace(output)


def installer_art(symbol_path: Path, output: Path, size: tuple[int, int], compact: bool) -> None:
    width, height = size
    image = Image.new("RGBA", size, BACKGROUND + (255,))
    ambience = Image.new("L", size)
    draw = ImageDraw.Draw(ambience)
    draw.ellipse((-width // 2, height // 5, width + width // 2, height * 4 // 5), fill=90)
    ambience = ambience.filter(ImageFilter.GaussianBlur(width // 3))
    image.paste((33, 67, 22, 255), (0, 0, width, height), ambience)
    symbol = Image.open(symbol_path).convert("RGBA")
    bounds = symbol.getbbox()
    if bounds:
        symbol = symbol.crop(bounds)
    maximum = round(width * (0.66 if compact else 0.72))
    symbol.thumbnail((maximum, maximum), Image.Resampling.LANCZOS)
    top = (height - symbol.height) // 2 if compact else round(height * 0.18)
    image.alpha_composite(symbol, ((width - symbol.width) // 2, top))
    if not compact:
        font = ImageFont.truetype(r"C:\Windows\Fonts\bahnschrift.ttf", round(width * 0.105))
        caption = "SYNCORE"
        text_draw = ImageDraw.Draw(image)
        text_width = tracked_width(text_draw, caption, font, round(width * 0.018))
        tracked(text_draw, ((width - text_width) / 2, round(height * 0.58)), caption, font, (244, 247, 242, 255), round(width * 0.018))
        text_draw.rounded_rectangle((round(width * 0.18), round(height * 0.70), round(width * 0.82), round(height * 0.704)), 2, fill=LIME + (210,))
    image.convert("RGB").save(output, format="PNG", optimize=True)


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--ffmpeg", type=Path, required=True)
    parser.add_argument("--root", type=Path, default=Path(__file__).resolve().parents[2])
    parser.add_argument("--installer-only", action="store_true")
    args = parser.parse_args()
    startup = args.root / "Codigo/assets/Console/Startup"
    symbol = args.root / "Codigo/assets/Branding/SynCore/syncore-symbol-color-transparent-2048.png"
    font = Path(r"C:\Windows\Fonts\bahnschrift.ttf")
    branding = args.root / "Codigo/assets/Branding/SynCore"
    installer_art(symbol, branding / "syncore-installer-wizard.png", (656, 1256), False)
    installer_art(symbol, branding / "syncore-installer-wizard-small.png", (220, 220), True)
    if not args.installer_only:
        encode(args.ffmpeg, startup / "SynCore_startup_visual.mp4", symbol, font, 2.70, False)
        encode(args.ffmpeg, startup / "SynCore_startup_reduced_visual.mp4", symbol, font, 0.90, True)


if __name__ == "__main__":
    main()
