"""Optional OCR character sweep. Run from the repository root with Pillow and Noto CJK."""
from pathlib import Path
import random
import subprocess
import tempfile
from PIL import Image, ImageDraw, ImageFont, ImageFilter

runner = ['dotnet', 'run', '--project', 'tests', '-c', 'Release']
with tempfile.TemporaryDirectory() as directory:
    folder = Path(directory)
    subprocess.run([*runner, '--', '--han-alphabet', folder / 'alphabet'], check=True)
    han = (folder / 'alphabet').read_text(encoding='utf-8').splitlines()
    print(f'{len(han)} unique Han characters per pass', flush=True)
    variants = [(12, 'Regular', 0), (14, 'Regular', 0), (18, 'Regular', 0),
                (12, 'Bold', .5), (14, 'Regular', .55), (18, 'Bold', .5)]
    with (folder / 'lines').open('w', encoding='utf-8') as lines, (folder / 'gray').open('wb') as gray:
        for i, (size, weight, blur) in enumerate(variants):
            random.Random(i).shuffle(han)
            face = ImageFont.truetype(f'/usr/share/fonts/opentype/noto/NotoSansCJK-{weight}.ttc', size, index=2)
            for j in range(0, len(han), 8):
                label = ''.join(han[j:j+8])
                image = Image.new('L', (210, 40), 55)
                ImageDraw.Draw(image).text((4, 20), label, font=face, anchor='lm', fill=242)
                if blur:
                    image = image.filter(ImageFilter.GaussianBlur(blur))
                gray.write(image.tobytes())
                lines.write(f'{i} {label}\n')
    subprocess.run([*runner, '--no-build', '--', '--han-scan', directory], check=True)
