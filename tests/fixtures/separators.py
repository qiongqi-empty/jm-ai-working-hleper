"""Optional typography matrix. Use Pillow, Noto CJK and the repository's OCR model."""
from pathlib import Path
from tempfile import TemporaryDirectory
import gzip
import subprocess
import sys
from PIL import Image, ImageDraw, ImageFont, ImageFilter

with TemporaryDirectory() as folder:
    root = Path(folder)
    mini = bytearray()
    with (root / 'tiles').open('wb') as data, (root / 'names').open('w', encoding='utf-8') as names:
        for size in (12, 14, 17, 18):
            for weight in ('Regular', 'Bold'):
                face = ImageFont.truetype(f'/usr/share/fonts/opentype/noto/NotoSansCJK-{weight}.ttc', size, index=2)
                for actor in ('许清禾', '陆沉舟', '老孙', '抱娃的渔民媳妇', '林知夏'):
                    for divider in '·-_.—•一':
                        for blur in (0, .5):
                            label = actor + divider + '冬装'
                            tile = Image.new('L', (round(47.5 * size), 120), 30)
                            draw = ImageDraw.Draw(tile)
                            draw.rectangle((0, 60, tile.width-1, 119), 55)
                            draw.text((10, 28), '@', font=face, fill=245, anchor='lm')
                            draw.text((10+size, 28), label + '：锁定人物', font=face, fill=245, anchor='lm')
                            draw.text((10, 88), label, font=face, fill=245, anchor='lm')
                            pixels = tile.filter(ImageFilter.GaussianBlur(blur)).tobytes()
                            data.write(pixels)
                            if size == 12 and weight == 'Regular' and actor == '许清禾' and blur == .5:
                                mini.extend(pixels)
                            names.write(f'{size} {weight} {label} {blur}\n')
    if '--refresh' in sys.argv:
        Path(__file__).with_name('separatorRows.gray.gz').write_bytes(gzip.compress(mini, mtime=0))
    subprocess.run(['dotnet', 'run', '--project', 'tests', '-c', 'Release', '--', '--separators', folder], check=True)
