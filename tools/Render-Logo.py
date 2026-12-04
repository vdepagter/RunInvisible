"""Renders the SVGs in assets/ to PNGs and a multi-size .ico with headless Microsoft Edge + Pillow.

Usage: python tools/Render-Logo.py
Writes assets/logo-256.png, assets/logo-512.png, src/RunInvisible.ico and
assets/social-preview.png (1280x640, for GitHub's Settings > General > Social preview).
"""
import pathlib
import subprocess
import tempfile
import time

from PIL import Image

ROOT = pathlib.Path(__file__).resolve().parent.parent
ASSETS = ROOT / "assets"
EDGE = next(p for p in [
    pathlib.Path(r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"),
    pathlib.Path(r"C:\Program Files\Microsoft\Edge\Application\msedge.exe"),
] if p.exists())


def render(svg: pathlib.Path, width: int, height: int, scale: int, out: pathlib.Path,
           transparent: bool = True) -> None:
    out.unlink(missing_ok=True)
    with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as tmp:
        html = pathlib.Path(tmp) / "page.html"
        html.write_text(
            "<html><body style='margin:0;background:transparent'>"
            f"<img src='{svg.as_uri()}' width='{width}' height='{height}' style='display:block'>"
            "</body></html>", encoding="utf-8")
        subprocess.run([
            str(EDGE), "--headless=new", "--disable-gpu", "--hide-scrollbars",
            f"--default-background-color={'00000000' if transparent else 'FFFFFFFF'}",
            f"--user-data-dir={tmp}\\profile", f"--window-size={width},{height}",
            f"--force-device-scale-factor={scale}", f"--screenshot={out}", html.as_uri(),
        ], check=True, capture_output=True, timeout=60)
        for _ in range(20):
            if out.exists():
                break
            time.sleep(0.5)
        if not out.exists():
            raise RuntimeError(f"Edge wrote no screenshot for {svg.name}")


def main() -> None:
    logo = ASSETS / "logo.svg"
    big = ASSETS / "logo-512.png"
    render(logo, 256, 256, 2, big)
    render(logo, 256, 256, 1, ASSETS / "logo-256.png")
    master = Image.open(big).convert("RGBA")
    sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
    master.save(ROOT / "src" / "RunInvisible.ico", sizes=[(s, s) for s in sizes])

    preview = ASSETS / "social-preview.png"
    render(ASSETS / "social-preview.svg", 1280, 640, 1, preview, transparent=False)
    Image.open(preview).convert("RGB").save(preview, optimize=True)
    print("ok")


if __name__ == "__main__":
    main()
