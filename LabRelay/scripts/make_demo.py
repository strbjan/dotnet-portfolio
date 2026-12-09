#!/usr/bin/env python3
"""Build a self-contained HTML replay by recording a fresh, isolated LabRelay run."""
import json
import os
import pathlib
import socket
import subprocess
import tempfile
import time
import urllib.error
import urllib.request

root=pathlib.Path(__file__).resolve().parents[1]
dotnet=os.environ.get("DOTNET","dotnet")
with socket.socket() as sock:
    sock.bind(("127.0.0.1",0))
    url=f"http://127.0.0.1:{sock.getsockname()[1]}"
subprocess.run([dotnet,"build","--nologo"],cwd=root,check=True)
order=["final","duplicate","broken","corrected"]

def get(path,raw=False,post=False):
    request=urllib.request.Request(url+"/api/"+path,data=b"{}" if post else None,headers={"Content-Type":"application/json"})
    try:
        response=urllib.request.urlopen(request,timeout=4)
    except urllib.error.HTTPError as error:
        if error.code!=422: raise
        response=error
    with response:
        return response.read().decode() if raw else json.load(response)

def stable(receipt):
    receipt["received"]=f"2026-03-04T10:20:{receipt['sequence']:02d}Z"
    return receipt
def stable_inbox(inbox):
    for receipt in inbox["active"]+inbox["events"]: stable(receipt)
    return inbox

with tempfile.TemporaryDirectory() as tmp:
    process=subprocess.Popen([dotnet,"bin/Debug/net10.0/LabRelay.dll","--urls",url],cwd=root,
        stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL,
        env={**os.environ,"LABRELAY_DB":str(pathlib.Path(tmp)/"lab.db"),"LABRELAY_PRACTICE_URL":"http://127.0.0.1:1/","LABRELAY_ROLE":"lab"})
    try:
        for attempt in range(60):
            try:
                empty=get("inbox")
                break
            except OSError:
                if process.poll() is not None: raise RuntimeError("Demo server exited")
                time.sleep(.10)
        else:
            raise RuntimeError("Demo server did not start")
        by_id={s["id"]:s for s in get("fixtures")}
        steps=[]
        for key in order:
            receipt=stable(get("fixtures/"+key,post=True))
            steps.append({"id":key,"payload":get("fixtures/"+key,raw=True),"receipt":receipt,"inbox":stable_inbox(get("inbox"))})
    finally:
        process.terminate()
        process.wait(timeout=8)
assert [s["receipt"]["outcome"] for s in steps]==["accepted","duplicate","rejected","corrected"]
assets=root/"wwwroot"
html=(assets/"index.html").read_text().replace('href="./"','href="#"')
html=html.replace('<a class="secondary" href="transport.html">Delivery control</a>','')
html=html.replace('<link rel="stylesheet" href="style.css">',"<style>\n"+(assets/"style.css").read_text()+"\n</style>")
recorded=json.dumps({"scenarios":[by_id[k] for k in order],"steps":steps,"empty":empty},ensure_ascii=False,separators=(",",":")).replace("<","\\u003c")
html=html.replace('<script defer src="app.js"></script>',"<script>window.LABRELAY_RECORDING="+recorded+";</script>")
html=html.replace("</body>","<script>\n"+(assets/"app.js").read_text()+"\n</script>\n</body>")
html=html.replace("Portfolio simulation. No real patients, diagnosis, CGM or ELGA connection.","Read-only replay of four real API responses. No .NET installation needed to view this file.")
html=html.replace("Send a test bundle","Inspect a recorded step").replace("Use a scenario or run them in sequence.","Each step shows the saved ledger and fixture.").replace("Inspect last fixture JSON","Inspect recorded fixture JSON")
(root/"docs/demo.html").write_text(html,encoding="utf-8")
print("Written docs/demo.html from verified isolated API responses.")
