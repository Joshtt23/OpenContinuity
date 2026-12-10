"""Screen-sized logo wallpaper pair (owner preference: pure black, logo as designed).

Sized exactly to the target screen so One UI does not zoom/crop it.
lock : black canvas, logo pasted (horizontally centred, centre at centre_y px)
home : same image, GaussianBlur(height / blur_divisor), brightness x1.25 (iOS-style blurred home)

usage: python -I make_fit_wallpaper.py <logo> <out_lock> <out_home> <width> <height> <logo_px> <centre_y> [blur_divisor=90]
"""
import sys

from PIL import Image, ImageEnhance, ImageFilter


def main(argv):
    if len(argv) < 8:
        sys.exit(__doc__)
    logo_path, out_lock, out_home = argv[1], argv[2], argv[3]
    w, h, logo_px, cy = (int(v) for v in argv[4:8])
    blur_div = float(argv[8]) if len(argv) > 8 else 90.0
    logo = Image.open(logo_path).convert("RGB").resize((logo_px, logo_px), Image.LANCZOS)
    lock = Image.new("RGB", (w, h), (0, 0, 0))
    lock.paste(logo, (w // 2 - logo_px // 2, cy - logo_px // 2))
    lock.save(out_lock, optimize=True)
    home = ImageEnhance.Brightness(lock.filter(ImageFilter.GaussianBlur(h / blur_div))).enhance(1.25)
    home.save(out_home, optimize=True)
    print(out_lock)
    print(out_home)


if __name__ == "__main__":
    main(sys.argv)
