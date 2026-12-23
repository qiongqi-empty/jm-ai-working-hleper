"""Regenerate synthetic popups and paired Chinese glyph fixtures (Pillow)."""
from pathlib import Path
from PIL import Image, ImageDraw, ImageFont, ImageFilter
from io import BytesIO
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

# Names representative of the narrow, single-result popup at three zoom levels.
for zoom in (80, 100, 120):
    factor = zoom/100
    for kind, label in [('clip','县城国营大饭店后院_智能…'), ('full','草坪_智能超清 4K'), ('other','县城国营大饭店后院-智能…')]:
        image = Image.new('L', (400, 200), 12)
        draw = ImageDraw.Draw(image)
        draw.rounded_rectangle((20, 20, 19+round(240*factor), 19+round(88*factor)), 14, 38)
        face = ImageFont.truetype('/usr/share/fonts/opentype/noto/NotoSansCJK-Regular.ttc', round(14*factor), index=2)
        draw.text((20+round(12*factor),20+round(20*factor)), '引用素材', fill=110, font=face, anchor='lm')
        draw.text((20+round(52*factor),20+round(60*factor)), label, fill=245, font=face, anchor='lm')
        Path(__file__).with_name(f'{kind}{zoom}.gray.gz').write_bytes(gzip.compress(image.tobytes(),mtime=0))

# A generated one-result menu. Tests place this over different canvas backgrounds.
image = Image.new('L', (240, 88), 0)
draw = ImageDraw.Draw(image)
draw.rounded_rectangle((0, 0, 239, 87), 16, 38)
small = ImageFont.truetype('/usr/share/fonts/opentype/noto/NotoSansCJK-Regular.ttc', 12, index=2)
draw.text((12, 21), '输入 “@” 引用素材', font=small, fill=108, anchor='lm')
draw.rounded_rectangle((4, 36, 235, 83), 12, 54)
draw.rounded_rectangle((12, 44, 43, 75), 8, 168)
draw.text((52, 60), '庄园海选草坪', font=font, fill=245, anchor='lm')
Path(__file__).with_name('lawn.gray.gz').write_bytes(gzip.compress(image.tobytes(), mtime=0))

# A 125% menu centered on the @, with only the end of a long label hidden.
for filename, label in [('village', '白沙湾村口晒谷场与村部_…'), ('prefix', '白沙湾村口晒谷场与村部…')]:
    image = Image.new('L', (300, 110), 0)
    draw = ImageDraw.Draw(image)
    draw.rounded_rectangle((0, 0, 299, 109), 19, 38)
    face = ImageFont.truetype('/usr/share/fonts/opentype/noto/NotoSansCJK-Regular.ttc', 17, index=2)
    draw.text((14, 26), '输入 “@” 引用素材', font=font, fill=108, anchor='lm')
    draw.rounded_rectangle((5, 45, 294, 104), 15, 54)
    draw.rounded_rectangle((15, 55, 54, 94), 10, 170)
    draw.text((65, 75), label, font=face, fill=245, anchor='lm')
    Path(__file__).with_name(filename + '.gray.gz').write_bytes(gzip.compress(image.tobytes(), mtime=0))

# A variant that looks like another complete costume until the final dots.
image = Image.new('L', (320, 320), 12)
draw = ImageDraw.Draw(image)
draw.rounded_rectangle((40, 20, 279, 263), 15, 38)
draw.text((52, 35), '引用素材', fill=110, font=font, anchor='lm')
for i, label in enumerate(['柳如烟_慈善晚宴高定礼服…', '柳如烟_慈善晚宴高定礼服',
                           '柳如烟_智能超清 4K', '柳如烟']):
    y = 80 + 52*i
    draw.rounded_rectangle((52,y-16,83,y+15), 8, 150)
    draw.text((92,y), label, fill=245, font=font, anchor='lm')
Path(__file__).with_name('costumes.gray.gz').write_bytes(gzip.compress(image.tobytes(),mtime=0))

# Paired name crops. Compression and resampling can change a single OCR
# character even at high confidence. Only generated pixels are stored.

def label_image(text, size, weight, blur=0, scale=1):
    face = ImageFont.truetype(f'/usr/share/fonts/opentype/noto/NotoSansCJK-{weight}.ttc', size, index=2)
    tile = Image.new('L', (240, 40), 38)
    ImageDraw.Draw(tile).text((5, 18), text, font=face, fill=235, anchor='lm')
    tile = tile.resize((int(240*scale), int(40*scale))).resize(tile.size)
    output = BytesIO()
    tile.filter(ImageFilter.GaussianBlur(blur)).save(output, 'JPEG', quality=80)
    return Image.open(output).crop((0, 0, 128, 32))

fisher = '抱娃的渔民媳妇'
matrix = bytearray()
for size in range(11, 17):
    for weight in ('Regular', 'Bold'):
        for blur in (0, .4, .65, .8):
            for scale in (1, .88, .72):
                for label in (fisher, '抱娃的渔民娘妇'):
                    matrix.extend(label_image(label, size, weight, blur, scale).tobytes())
Path(__file__).with_name('glyphs.gray.gz').write_bytes(gzip.compress(matrix, mtime=0))

image = Image.new('L', (320, 240), 12)
draw = ImageDraw.Draw(image)
draw.rounded_rectangle((40, 20, 279, 159), 15, 38)
draw.text((52, 41), '输入 “@” 引用素材', font=small, fill=108, anchor='lm')
for y in (80, 132):
    draw.rounded_rectangle((52, y-16, 83, y+15), 8, 150)
image.paste(label_image(fisher, 14, 'Regular', .65, .88), (88, 62))
draw.text((93, 132), fisher + '-冬装', font=font, fill=245, anchor='lm')
Path(__file__).with_name('fisher.gray.gz').write_bytes(gzip.compress(image.tobytes(), mtime=0))

# Minimal stroke differences in short names, independent of OCR.
pairs = bytearray()
for size in (11, 14, 16, 18):
    for weight in ('Regular', 'Bold'):
        for group in ('未末', '土士', '日目', '千干', '己已', '白百', '渔鱼', '媳娘', '娃姓', '天夫'):
            for ch in group:
                pairs.extend(label_image('林' + ch + '清', size, weight).tobytes())
Path(__file__).with_name('strokes.gray.gz').write_bytes(gzip.compress(pairs, mtime=0))

# Separate rows on normal and hover backgrounds, including a narrow left
# margin and a 125% two-row menu (300 x 175 physical pixels).
def two_rows(name, variant, weight='Regular', highlighted=0, size=18):
    image = Image.new('L', (300, 175), 0)
    draw = ImageDraw.Draw(image)
    draw.rounded_rectangle((0, 0, 299, 174), 20, 38)
    draw.text((15, 26), '输入 “@” 引用素材', font=font, fill=108, anchor='lm')
    face = ImageFont.truetype(f'/usr/share/fonts/opentype/noto/NotoSansCJK-{weight}.ttc', size, index=2)
    for row, text in enumerate([name, variant]):
        y = 75 + row * 65
        if row == highlighted:
            draw.rounded_rectangle((5, y-30, 294, y+29), 15, 55)
        draw.rounded_rectangle((15, y-20, 54, y+19), 9, 226)
        draw.rectangle((24, y-14, 34, y+14), 68)
        draw.text((65, y), text, font=face, fill=245, anchor='lm')
    return image.tobytes()

for file, name in [('strong', '大壮'), ('aunt', '老孙家婶子'), ('fisherHover', '抱娃的渔民媳妇')]:
    Path(__file__).with_name(file + '.gray.gz').write_bytes(
        gzip.compress(two_rows(name, name + '-冬装'), mtime=0))

# Real OCR reproduction. At some sizes the standard white padding
# can cause the model to drop 婶 even when all emitted tokens score highly.
def row_strip(face, text, fill):
    tile = Image.new('L', (200, 36), fill)
    ImageDraw.Draw(tile).text((5, 18), text, font=face, fill=245, anchor='lm')
    return tile.tobytes()

strips = bytearray()
for size in (12, 14, 17, 18):
    for weight in ('Regular', 'Bold'):
        face = ImageFont.truetype(f'/usr/share/fonts/opentype/noto/NotoSansCJK-{weight}.ttc', size, index=2)
        for name, alternate in [('老孙家婶子', '老孙家嫂子'), ('抱娃的渔民媳妇', '抱娃的渔民娘妇'),
                                ('林知夏', '林知春'), ('张未明', '张末明'),
                                ('大壮哥', '大壮叔'), ('县城国营大饭店', '县城国营大酒店')]:
            for text in (name, name + '-冬装', alternate, name[:-2] + name[-1]):
                for fill in (38, 55):
                    strips.extend(row_strip(face, text, fill))
Path(__file__).with_name('omissions.gray.gz').write_bytes(gzip.compress(strips, mtime=0))

# Leave all glyphs visible while tests make the first transcription fail.
Path(__file__).with_name('xiaoman.gray.gz').write_bytes(
    gzip.compress(two_rows('陆小满', '陆小满-冬装'), mtime=0))

# One remaining plain-text @ line between two linked thumbnail rows.
def prompt_band(size, weight, token):
    face = ImageFont.truetype(f'/usr/share/fonts/opentype/noto/NotoSansCJK-{weight}.ttc', size, index=2)
    band = Image.new('L', (256, 40), 30)
    draw = ImageDraw.Draw(band)
    draw.text((10, 18), token, font=face, fill=245, anchor='lm')
    draw.text((10+size, 18), '许清禾', font=face, fill=245, anchor='lm')
    draw.text((10+4*size, 18), '：锁定人物', font=face, fill=245, anchor='lm')
    return band.tobytes()

bands = bytearray()
for size in (12, 14, 16, 17, 18, 20, 21):
    for weight in ('Regular', 'Bold'):
        for token in ('@', '◎', '○', '国', ' '):
            bands.extend(prompt_band(size, weight, token))
Path(__file__).with_name('remaining.gray.gz').write_bytes(gzip.compress(bands, mtime=0))

# Single highlighted three-character result, no second row for corroboration.
def director_menu(label):
    menu = Image.new('L', (300, 110), 0)
    draw = ImageDraw.Draw(menu)
    draw.rounded_rectangle((0, 0, 299, 109), 19, 38)
    draw.text((14, 26), '输入 “@” 引用素材', font=font, fill=108, anchor='lm')
    draw.rounded_rectangle((5, 45, 294, 104), 15, 54)
    draw.rounded_rectangle((15, 55, 54, 94), 10, 170)
    face = ImageFont.truetype('/usr/share/fonts/opentype/noto/NotoSansCJK-Regular.ttc', 18, index=2)
    draw.text((65, 75), label, font=face, fill=245, anchor='lm')
    return menu.tobytes()

Path(__file__).with_name('separator.gray.gz').write_bytes(gzip.compress(director_menu('许清禾-冬装'), mtime=0))
Path(__file__).with_name('dotted.gray.gz').write_bytes(gzip.compress(director_menu('陆沉舟·冬装'), mtime=0))
Path(__file__).with_name('director.gray.gz').write_bytes(gzip.compress(director_menu('罗主任'), mtime=0))
others = b''.join(director_menu(label) for label in ('罗主住', '罗任', '罗主任-冬装', '罗主任2', ''))
face = ImageFont.truetype('/usr/share/fonts/opentype/noto/NotoSansCJK-Regular.ttc', 18, index=2)
prompt = Image.new('L', (855, 60), 30)
for x, text in [(10, '@'), (28, '罗主任'), (82, '：锁定人物')]:
    ImageDraw.Draw(prompt).text((x, 30), text, font=face, fill=245, anchor='lm')
Path(__file__).with_name('directorChecks.gray.gz').write_bytes(gzip.compress(others + prompt.tobytes(), mtime=0))

# At 12 px the real model can read 媳 as 娘 on the highlighted original
# while reading the same character correctly in the longer outfit label.
def fisher_pairs(size):
    tiles = bytearray()
    for weight in ('Regular', 'Bold'):
        face = ImageFont.truetype(f'/usr/share/fonts/opentype/noto/NotoSansCJK-{weight}.ttc', size, index=2)
        for scale in (1, .88, .72):
            for blur in (0, .4, .65, .8):
                for label, fill in [(fisher, 55), (fisher + '-冬装', 38), ('抱娃的渔民娘妇', 55)]:
                    tile = Image.new('L', (238, 40), fill)
                    ImageDraw.Draw(tile).text((5, 19), label, font=face, fill=245, anchor='lm')
                    scaled = tile.resize((round(238*scale), round(40*scale))).resize(tile.size)
                    tiles.extend(scaled.filter(ImageFilter.GaussianBlur(blur)).tobytes())
    return tiles

Path(__file__).with_name('fisherPairs.gray.gz').write_bytes(gzip.compress(fisher_pairs(12), mtime=0))

# Minimal fabricated prompt lines and candidates. No original script text.
story = bytearray()
for size, name in [(14, '跟班甲'), (14, '大婶'), (18, '大婶'),
                   (17, '白沙湾村口晒谷场与村部'), (12, '老孙家婶子·冬装'), (18, '陆沉舟·冬装')]:
    face = ImageFont.truetype('/usr/share/fonts/opentype/noto/NotoSansCJK-Regular.ttc', size, index=2)
    tile = Image.new('L', (round(47.5*size), 120), 30)
    draw = ImageDraw.Draw(tile)
    draw.rectangle((0, 60, tile.width-1, 119), 55)
    draw.text((10, 28), '@', font=face, fill=245, anchor='lm')
    draw.text((10+size, 28), name + '：锁定人物', font=face, fill=245, anchor='lm')
    draw.text((10, 88), name, font=face, fill=245, anchor='lm')
    story.extend(tile.tobytes())
Path(__file__).with_name('storyRows.gray.gz').write_bytes(gzip.compress(story, mtime=0))

# Sharp competing spellings for disputed cells in the bound-name OCR matrix.
rivals = bytearray()
for size in range(11, 17):
    for weight in ('Regular', 'Bold'):
        for label in ('抱娃的渔民她妇', '抱娃的渔民姐妇', '抱娃的渔民妮妇', '胞娃的渔民媳妇'):
            rivals.extend(label_image(label, size, weight).tobytes())
Path(__file__).with_name('bindingRivals.gray.gz').write_bytes(gzip.compress(rivals, mtime=0))
