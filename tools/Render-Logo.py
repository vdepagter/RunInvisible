"""Renders assets/logo.svg to PNGs and a multi-size .ico with headless Microsoft Edge + Pillow.

Usage: python tools/Render-Logo.py
Writes assets/logo-256.png, assets/logo-512.png and src/RunInvisible.ico.
"""
import pathlib
import subprocess
import tempfile
import time

from PIL import Image

ROOT = pathlib.Path(__file__).resolve().parent.parent
SVG = ROOT / "assets" / "logo.svg"
EDGE = next(p for p in [
    pathlib.Path(r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"),
    pathlib.Path(r"C:\Program Files\Microsoft\Edge\Application\msedge.exe"),
] if p.exists())


def render(scale: int, out: pathlib.Path) -> None:
    size = 256
    with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as tmp:
        html = pathlib.Path(tmp) / "logo.html"
        html.write_text(
            "<html><body style='margin:0;background:transparent'>"
            f"<img src='{SVG.as_uri()}' width='{size}' height='{size}' style='display:block'>"
            "</body></html>", encoding="utf-8")
        subprocess.run([
            str(EDGE), "--headless=new", "--disable-gpu", "--hide-scrollbars",
            "--default-background-color=00000000", f"--user-data-dir={tmp}\\profile",
            f"--window-size={size},{size}", f"--force-device-scale-factor={scale}", f"--screenshot={out}", html.as_uri(),
        ], check=True, capture_output=True, timeout=60)
        for _ in range(20):
            if out.exists():
                break
            time.sleep(0.5)
        if not out.exists():
            raise RuntimeError(f"Edge wrote no screenshot at scale {scale}")


def main() -> None:
    assets = ROOT / "assets"
    big = assets / "logo-512.png"
    render(2, big)
    render(1, assets / "logo-256.png")
    master = Image.open(big).convert("RGBA")
    sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
    master.save(ROOT / "src" / "RunInvisible.ico", sizes=[(s, s) for s in sizes])
    print("ok")


if __name__ == "__main__":
    main()
