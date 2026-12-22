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
