"""Render the ScopeFind SVG into transparent PNGs and a seven-frame Windows ICO."""
from __future__ import annotations

from io import BytesIO
import os
from pathlib import Path
import shutil
import struct
import subprocess
from tempfile import TemporaryDirectory

from PIL import Image

HERE = Path(__file__).resolve().parent
STEM = "scope-find"
RENDER_SIZE = 2048
PNG_SIZES = (1024, 512, 256, 128, 64, 48, 32, 16)
ICO_SIZES = (16, 24, 32, 48, 64, 128, 256)


def find_edge() -> Path:
    override = os.environ.get("SCOPE_FIND_EDGE")
    if override:
        edge = Path(override).expanduser().resolve()
        if not edge.is_file():
            raise SystemExit("SCOPE_FIND_EDGE does not point to msedge.exe")
        return edge
    for name in ("msedge.exe", "msedge"):
        if candidate := shutil.which(name):
            return Path(candidate).resolve()
    for name in ("PROGRAMFILES(X86)", "PROGRAMFILES", "LOCALAPPDATA"):
        if base := os.environ.get(name):
            edge = Path(base) / "Microsoft" / "Edge" / "Application" / "msedge.exe"
            if edge.is_file():
                return edge.resolve()
    raise SystemExit("Microsoft Edge not found; set SCOPE_FIND_EDGE to msedge.exe")


def render(svg: str) -> Image.Image:
    edge = find_edge()
    # Use an isolated profile. The only page is a temporary local rendering document.
    with TemporaryDirectory(prefix="scope-find-icon-") as work:
        root = Path(work)
        page = root / "icon.html"
        raw = root / "render.png"
        page.write_text(f"""<!doctype html><html lang="en"><meta charset="utf-8">
<style>
html,body{{margin:0;background:transparent;width:100%;height:100%;overflow:hidden}}
svg{{display:block;width:{RENDER_SIZE}px;height:{RENDER_SIZE}px}}
</style><body>{svg}</body></html>""", encoding="utf-8")
        result = subprocess.run([
            str(edge), "--headless=new", "--disable-gpu", "--hide-scrollbars",
            "--no-first-run", "--no-default-browser-check", "--disable-background-networking",
            "--disable-extensions", "--force-device-scale-factor=1",
            "--default-background-color=00000000",
            f"--user-data-dir={root / 'profile'}",
            f"--window-size={RENDER_SIZE},{RENDER_SIZE}", f"--screenshot={raw}",
            page.as_uri(),
        ], cwd=root, capture_output=True, timeout=60)
        if result.returncode or not raw.is_file():
            raise SystemExit("Edge could not render the icon: " + result.stderr.decode(errors="replace"))
        with Image.open(raw) as bitmap:
            image = bitmap.convert("RGBA")
        if image.size != (RENDER_SIZE, RENDER_SIZE):
            raise SystemExit(f"Unexpected Edge viewport: {image.size}")
        alpha = image.getchannel("A")
        # Verify real transparency and a complete tile (including padded edges).
        bounds = alpha.getbbox()
        if not bounds or not all(0 < x < RENDER_SIZE for x in bounds):
            raise SystemExit("The SVG is clipped or the screenshot has an opaque background")
        if alpha.getpixel((RENDER_SIZE // 2, RENDER_SIZE // 2)) != 255:
            raise SystemExit("The tile did not render as expected")
        return image


def resize(master: Image.Image, size: int) -> Image.Image:
    image = master.resize((size, size), Image.Resampling.LANCZOS)
    # Suppress near-invisible Lanczos ringing in the transparent corners.
    coverage = image.getchannel("A").point([0] * 3 + [255] * 253)
    return Image.composite(image, Image.new("RGBA", image.size), coverage)


def png_bytes(image: Image.Image) -> bytes:
    png = BytesIO()
    image.save(png, format="PNG", optimize=True)
    return png.getvalue()


def ico_bytes(pngs: dict[int, bytes]) -> bytes:
    # Write ICONDIR explicitly so every independent RGBA PNG is kept verbatim.
    header = bytearray(struct.pack("<HHH", 0, 1, len(ICO_SIZES)))
    offset = len(header) + 16 * len(ICO_SIZES)
    for size in ICO_SIZES:
        data = pngs[size]
        header.extend(struct.pack("<BBBBHHII", size % 256, size % 256, 0, 0, 1, 32, len(data), offset))
        offset += len(data)
    return bytes(header) + b"".join(pngs[size] for size in ICO_SIZES)


def main() -> None:
    source = HERE / f"{STEM}.svg"
    master = render(source.read_text(encoding="utf-8"))
    pngs = {size: png_bytes(resize(master, size))
            for size in sorted(set(PNG_SIZES) | set(ICO_SIZES))}
    for size in PNG_SIZES:
        (HERE / f"{STEM}-{size}.png").write_bytes(pngs[size])
    (HERE / f"{STEM}.ico").write_bytes(ico_bytes(pngs))
    print(f"Built {len(PNG_SIZES)} PNGs and a {len(ICO_SIZES)}-frame ICO from {source.name}")


if __name__ == "__main__":
    main()
