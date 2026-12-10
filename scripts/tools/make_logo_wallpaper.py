"""Build an iOS-style wallpaper pair from a logo on a black background.

lock : sharp logo on a dark navy background with a soft glow, placed low so the lock-screen clock/widgets
       don't cover it (works for landscape and portrait crops of a square canvas).
home : the same image heavily blurred and slightly darkened (iOS 'blur' home-screen style).

usage: python make_logo_wallpaper.py <logo.png> <out_dir> [--size 2560] [--logo-frac 0.25] [--center-y 0.62]
"""
import argparse
import os

from PIL import Image, ImageChops, ImageDraw, ImageEnhance, ImageFilter


def radial(size, center, radius, color, alpha):
    """Smooth glow: a solid disc blurred heavily (no visible banding rings)."""
    small = 512  # work at low resolution, then upscale; blur is smooth either way and much faster
    k = small / size
    mask = Image.new("L", (small, small), 0)
    d = ImageDraw.Draw(mask)
    r = radius * k * 0.55
    cx, cy = center[0] * k, center[1] * k
    d.ellipse([cx - r, cy - r, cx + r, cy + r], fill=alpha)
    mask = mask.filter(ImageFilter.GaussianBlur(r * 0.8)).resize((size, size), Image.BICUBIC)
    layer = Image.new("RGBA", (size, size), color + (255,))
    layer.putalpha(mask)
    return layer


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("logo")
    ap.add_argument("out_dir")
    ap.add_argument("--size", type=int, default=2560)
    ap.add_argument("--logo-frac", type=float, default=0.25, help="logo height as fraction of canvas")
    ap.add_argument("--center-y", type=float, default=0.62, help="logo centre as fraction of canvas height")
    ap.add_argument("--name", default="wallpaper", help="file-name prefix; apply-look.ps1 -Prefix uses the same value")
    ap.add_argument("--black", action="store_true", help="pure black background, no added glow ")
    a = ap.parse_args()

    S = a.size
    if a.black:
        cx, cy = S // 2, int(S * a.center_y)
        h = int(S * a.logo_frac)
        logo = Image.open(a.logo).convert("RGB").resize((h, h), Image.LANCZOS)
        lock = Image.new("RGB", (S, S), (0, 0, 0))
        lock.paste(logo, (cx - h // 2, cy - h // 2))
        home = lock.filter(ImageFilter.GaussianBlur(S / 60))
        home = ImageEnhance.Brightness(home).enhance(1.6)  # keep the blue visible after blurring
        os.makedirs(a.out_dir, exist_ok=True)
        lp = os.path.join(a.out_dir, f"{a.name}-lock.png")
        hp = os.path.join(a.out_dir, f"{a.name}-home-blur.png")
        lock.save(lp, optimize=True)
        home.save(hp, optimize=True)
        print(lp)
        print(hp)
        return
    # vertical navy gradient base
    base = Image.new("RGB", (S, S))
    top, bottom = (6, 12, 28), (2, 18, 30)
    px = base.load()
    for y in range(S):
        t = y / (S - 1)
        c = tuple(int(top[i] * (1 - t) + bottom[i] * t) for i in range(3))
        for x in range(S):
            px[x, y] = c
    base = base.convert("RGBA")

    cx, cy = S // 2, int(S * a.center_y)
    base = Image.alpha_composite(base, radial(S, (cx, cy), S * 0.55, (0, 140, 165), 120))
    base = Image.alpha_composite(base, radial(S, (int(S * 0.18), int(S * 0.15)), S * 0.6, (30, 50, 150), 110))
    base = Image.alpha_composite(base, radial(S, (int(S * 0.85), int(S * 0.3)), S * 0.5, (70, 30, 140), 80))

    logo = Image.open(a.logo).convert("RGB")
    h = int(S * a.logo_frac)
    logo = logo.resize((h, h), Image.LANCZOS)
    canvas = Image.new("RGB", (S, S), (0, 0, 0))
    canvas.paste(logo, (cx - h // 2, cy - h // 2))
    # black logo background -> 'lighten' blend makes it disappear into the wallpaper
    lock = ImageChops.lighter(base.convert("RGB"), canvas)

    # iOS-style home blur: strong blur, colour kept, slightly boosted saturation so it isn't muddy
    home = lock.filter(ImageFilter.GaussianBlur(S / 50))
    home = ImageEnhance.Color(home).enhance(1.3)
    home = ImageEnhance.Brightness(home).enhance(1.1)

    os.makedirs(a.out_dir, exist_ok=True)
    lp = os.path.join(a.out_dir, f"{a.name}-lock.png")
    hp = os.path.join(a.out_dir, f"{a.name}-home-blur.png")
    lock.save(lp, optimize=True)
    home.save(hp, optimize=True)
    print(lp)
    print(hp)


if __name__ == "__main__":
    main()
