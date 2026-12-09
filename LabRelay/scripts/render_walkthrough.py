#!/usr/bin/env python3
"""Render a short, silent overview from the captured integration test, not a fake screen recording."""
import json
import pathlib
import subprocess
import sys
import tempfile
from PIL import Image, ImageDraw, ImageFont

trace=pathlib.Path(sys.argv[1])
output=pathlib.Path(sys.argv[2]).resolve()
frames=json.loads(trace.read_text())
assert len(frames)==5

def mini(n):
    return ImageFont.truetype("DejaVuSansMono.ttf",n)
def bold(n):
    return ImageFont.truetype("DejaVuSans-Bold.ttf",n)
def regular(n):
    return ImageFont.truetype("DejaVuSans.ttf",n)

titles=[
    ("Saved locally. Practice offline.","The lab commits the result and dispatch intent together."),
    ("Recovered after restart.","The durable queue still has the same message ID."),
    ("Committed. No ACK.","The receiver wrote revision 2; the sender timed out."),
    ("Retried. Applied once.","The receiver recognizes the ID and returns a duplicate ACK."),
    ("Operator replay.","A rejected message stops retrying until an operator intervenes.")
]
w,h=960,540
styles={
 "delivered":("#15483c","#99edc6"),"retry":("#504023","#ffdb87"),
 "dead":("#632d3c","#ffd1cf"),"queued":("#263b68","#bfe3ff"),"sending":("#263b68","#bfe3ff")
}
def paint(frame,i):
    data=frame["state"];messages=data["lab"]["messages"];m=messages[0]
    applied=[x for x in data["practice"]["applications"] if x["messageId"]==m["messageId"]]
    outcomes=[x["outcome"] for x in data["lab"]["attempts"] if x["messageId"]==m["messageId"]]
    art=Image.new("RGB",(w,h),"#0d1d33");draw=ImageDraw.Draw(art)
    for x in range(0,w,24): draw.line((x,0,x,h),fill="#10243c")
    for y in range(0,h,24): draw.line((0,y,w,y),fill="#10243c")
    def t(x,y,txt,font,fill="#edf5ff"): draw.text((x,y),txt,font=font,fill=fill)
    def box(b,fill,edge):draw.rounded_rectangle(b,radius=13,fill=fill,outline=edge,width=1)
    draw.rectangle((0,0,w,6),fill="#80dcc3")
    t(40,31,"LABRELAY",bold(25));t(218,37,"/  DELIVERY RELIABILITY LAB",mini(14),"#8fd7c9")
    t(790,37,f"STAGE {i+1:02}/05",mini(14),"#9bb2c6")
    t(40,91,titles[i][0],bold(39));t(41,150,titles[i][1],regular(20),"#b9c9d8")
    box((40,206,425,390),"#132c48","#315574")
    box((535,206,920,390),"#132c48","#315574")
    draw.line((425,274,535,274),fill="#5eb7aa",width=2)
    draw.polygon(((530,267),(540,274),(530,281)),fill="#8debd0")
    t(59,223,"LAB / SQLITE OUTBOX",mini(14),"#8fd7c9")
    t(555,223,"PRACTICE / SQLITE INBOX",mini(14),"#8fd7c9")
    bg,fg=styles[m["state"]]
    box((59,252,268,285),bg,bg);t(71,259,m["state"].upper(),mini(15),fg)
    t(59,302,f"Revision {m['revision']}  |  {m['attempts']} attempt"+("s" if m["attempts"]!=1 else ""),regular(18))
    t(59,341,"Latest: "+outcomes[0],mini(13),"#bcd3ec")
    pstate="APPLIED ONCE" if len(applied)==1 else "NOT APPLIED"
    bg,fg=("#15483c","#99edc6") if applied else ("#384451","#d2e0ed")
    box((555,252,768,285),bg,bg);t(567,259,pstate,mini(15),fg)
    t(555,300,f"{len(applied)} application  |  {sum(x['duplicateAcks'] for x in applied)} duplicate ACK",regular(17))
    t(555,340,"Real HTTP • isolated local databases",mini(13),"#bcd3ec")
    t(41,426,"MESSAGE ID    "+m["messageId"],mini(16),"#8fd7c9")
    for j in range(5):draw.rounded_rectangle((41+j*175,471,200+j*175,479),radius=2,fill="#81e2c7" if j<=i else "#2b4662")
    t(41,502,"SYNTHETIC DATA ONLY  /  VERIFIED TWO-PROCESS TEST TRACE",mini(12),"#a7bed3")
    return art

with tempfile.TemporaryDirectory() as work:
    work=pathlib.Path(work)
    for i,frame in enumerate(frames):
        paint(frame,i).save(work/f"stage{i}.png")
    args=["ffmpeg","-v","error","-y"]
    for i in range(len(frames)):
        args+=["-loop","1","-framerate","12","-t","4.4","-i",str(work/f"stage{i}.png")]
    filt="".join(f"[{i}:v]fade=t=in:st=0:d=0.16,fade=t=out:st=4.23:d=0.16[v{i}];" for i in range(5))
    filt+="".join(f"[v{i}]" for i in range(5))+"concat=n=5:v=1:a=0[v]"
    args+=["-filter_complex_threads","1","-filter_complex",filt,"-map","[v]","-c:v","libx264","-preset","fast","-crf","25","-pix_fmt","yuv420p","-movflags","+faststart",str(output)]
    subprocess.run(args,check=True)
print(output.name)
