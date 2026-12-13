# Draws the icon files from assets/icon.svg, and the banner and social preview from assets/banner.html.
# Needs Pillow and Microsoft Edge:  python tools/make-art.py

import io
import pathlib
import subprocess
import tempfile

from PIL import Image

ROOT = pathlib.Path(__file__).resolve().parent.parent
EDGE = next(p for p in (pathlib.Path(r'C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe'),
                        pathlib.Path(r'C:\Program Files\Microsoft\Edge\Application\msedge.exe')) if p.exists())


def shoot(url, width, height, scale=1):
    with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as temp:
        target = pathlib.Path(temp) / 'shot.png'
        subprocess.run([str(EDGE), '--headless=new', '--disable-gpu', '--hide-scrollbars', f'--user-data-dir={temp}/profile',
                        f'--force-device-scale-factor={scale}', f'--window-size={width},{height}', '--default-background-color=00000000',
                        '--virtual-time-budget=2000', f'--screenshot={target}', url], check=True, capture_output=True, timeout=90)
        return Image.open(io.BytesIO(target.read_bytes())).convert('RGBA')


def icon():
    svg = (ROOT / 'assets' / 'icon.svg').read_text(encoding='utf-8')
    with tempfile.TemporaryDirectory() as temp:
        page = pathlib.Path(temp) / 'icon.html'
        page.write_text(f'<style>*{{margin:0}}svg{{display:block;width:512px;height:512px}}</style>{svg}', encoding='utf-8')
        big = shoot(page.as_uri(), 512, 512, 2).resize((1024, 1024), Image.LANCZOS)
    big.resize((512, 512), Image.LANCZOS).save(ROOT / 'assets' / 'icon.png')
    sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
    frames = [big.resize((s, s), Image.LANCZOS) for s in sizes]
    frames[-1].save(ROOT / 'src' / 'Kazoo' / 'Assets' / 'kazoo.ico', sizes=[(s, s) for s in sizes], append_images=frames[:-1])


if __name__ == '__main__':
    icon()
    banner = ROOT / 'assets' / 'banner.html'
    if banner.exists():
        (ROOT / 'docs').mkdir(exist_ok=True)
        shoot(banner.as_uri(), 1280, 420, 2).convert('RGB').save(ROOT / 'docs' / 'banner.png', optimize=True)
        shoot(banner.as_uri() + '?social', 1280, 640).convert('RGB').save(ROOT / 'docs' / 'social-preview.png', optimize=True)
    print('done')
