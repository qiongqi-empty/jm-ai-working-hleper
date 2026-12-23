"""Generate small synthetic node menu and empty editor frames. No user screenshots."""
from pathlib import Path
import gzip
from PIL import Image,ImageDraw,ImageFont

root=Path(__file__).parent
output=bytearray()
for w in (160,200,250):
    f=ImageFont.truetype('/usr/share/fonts/opentype/noto/NotoSansCJK-Regular.ttc',round(.07*w), index=2)
    tile=Image.new('L',(1000,900),13)
    pen=ImageDraw.Draw(tile)
    pen.rounded_rectangle((80,40,79+w,39+round(w*3.22)),12,38)
    pen.rounded_rectangle((85,40+round(.58*w),75+w,40+round(.76*w)),6,55)
    for i,label in enumerate(['文本','图片','视频','音频','时间线','表格']):
        y=40+int(w*(.27+i*.2))
        pen.text((80+w*.2,y),label,245,font=f,anchor='lm')
        pen.rectangle((80+w*.1,y-5,80+w*.14,y+5),outline=230)
    output.extend(tile.tobytes())
    tile=Image.new('L',(1000,900),13)
    pen=ImageDraw.Draw(tile)
    width=round(3.41*w)
    x=(1000-width)//2
    pen.rounded_rectangle((x,356,x+width-1,355+round(1.03*w)),14,30)
    pen.rounded_rectangle((x+10,365,x+round(.30*w),356+round(.30*w)),8,51)
    pen.text((x+round(.08*w),356+round(.44*w)),'上传最多 12 个参考图片，输入描述或示例素材',110,font=f,anchor='lm')
    pen.rounded_rectangle((460,356+round(.04*w)-round(.43*w)-45,539,356+round(.04*w)-round(.43*w)),4,28)
    output.extend(tile.tobytes())
(root/'nodes.gray.gz').write_bytes(gzip.compress(output,mtime=0))
