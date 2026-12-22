"""Regenerate a synthetic popup with a suffix before the exact name (Pillow)."""
from pathlib import Path
from PIL import Image, ImageDraw, ImageFont
import gzip

font = ImageFont.truetype('/usr/share/fonts/opentype/noto/NotoSansCJK-Regular.ttc', 14, index=2)
image = Image.new('L', (320, 320), 12)
draw = ImageDraw.Draw(image)
draw.rounded_rectangle((40, 20, 279, 263), 15, 38)
draw.text((52, 35), '引用素材', fill=110, font=font, anchor='lm')
for i, label in enumerate(['林知夏卧室', '林知夏', '林知夏-订婚礼服', '林知夏-慈善晚宴礼服']):
    y = 80 + 52*i
    draw.rounded_rectangle((52,y-16,83,y+15), 8, 150)
    draw.text((92,y), label, fill=245, font=font, anchor='lm')
data = gzip.compress(image.tobytes(), mtime=0)
Path(__file__).with_name('popup.gray.gz').write_bytes(data)

# Names representative of the narrow, single-result popup at two zoom levels.
for zoom in (80, 100, 120):
    factor = zoom/100
    for kind, label in [('clip','县城国营大饭店后院_智能…'), ('full','草坪_智能超清 4K'), ('other','县城国营大饭店后院-智能…')]:
        image = Image.new('L', (400, 200), 12)
        draw = ImageDraw.Draw(image)
        draw.rounded_rectangle((20, 20, 19+round(240*factor), 19+round(88*factor)), 14, 38)
        face = ImageFont.truetype('/usr/share/fonts/opentype/noto/NotoSansCJK-Regular.ttc', round(14*factor), index=2)
        draw.text((20+round(52*factor),20+round(60*factor)), label, fill=245, font=face, anchor='lm')
        Path(__file__).with_name(f'{kind}{zoom}.gray.gz').write_bytes(gzip.compress(image.tobytes(),mtime=0))
