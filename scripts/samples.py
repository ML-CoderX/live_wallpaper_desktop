"""Rebuild the two original samples and their stills. Requires Pillow and FFmpeg."""
import math
import pathlib
import subprocess
from PIL import Image, ImageDraw
root = pathlib.Path(__file__).resolve().parents[1] / "Samples"
w, h = 960, 540
img = Image.new("RGB", (w, h))
px = img.load()
for y in range(h):
    for x in range(w):
        f = (x*w + y*h) / (w*w+h*h)
        px[x,y] = tuple(round(a+(b-a)*f) for a,b in zip((16,24,39),(21,57,67)))
draw = ImageDraw.Draw(img, "RGBA")
for i in range(54):
    v=i/54
    points=[]
    for k in range(81):
        u=k/80
        y=.46+.15*math.sin(u*5+v*.95)+.09*math.sin(u*8-v*3)+v*.2+.004*math.sin(u*math.pi)
        points.append((u*w,y*h))
    rgb=(216,196,160) if i%8==0 else (122,231,211)
    draw.line(points,fill=(*rgb,round(255*(.08+.6*math.sin(v*math.pi)**2))),width=2 if i%8==0 else 1)
img.save(root/"Tide"/"preview.jpg", quality=91)
field=Image.new("RGB",(w,h),(23,39,38))
draw=ImageDraw.Draw(field,"RGBA")
for i in range(64):
    x=w*.09+i*w*.82/64
    height=h*(.013+.036*math.sin(i*.09)**2)
    draw.rectangle((x,h*.53-height*.5,x+w*.82/64*.42,h*.53+height*.5),fill=(234,184,128,round(255*(.35+.5*i/63))))
field.save(root/"Signal"/"preview.jpg",quality=91)
graph="nullsrc=s=320x180:r=30:d=6,geq=lum='92+44*sin(X/100+2*PI*T/6+2*sin(Y/60))+18*cos(Y/27-X/70)':cb='132+25*sin(X/80+Y/95+2*PI*T/6)':cr='123+39*cos(Y/57+X/120+2*PI*T/6)',scale=1920:1080:flags=bicubic"
def ff(*args):
    subprocess.run(["ffmpeg","-hide_banner","-loglevel","error","-y",*map(str,args)],check=True)
ff("-f","lavfi","-i",graph,"-c:v","libx264","-crf","21","-preset","fast","-pix_fmt","yuv420p","-movflags","+faststart",root/"Orbit"/"current.mp4")
ff("-ss",1,"-i",root/"Orbit"/"current.mp4","-frames:v",1,"-vf","scale=960:-1",root/"Orbit"/"preview.jpg")

