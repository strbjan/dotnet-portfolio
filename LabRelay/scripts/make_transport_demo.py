#!/usr/bin/env python3
"""Package the verified two-service integration trace as a self-contained HTML replay."""
import json
import pathlib
import subprocess
import sys
import tempfile

root=pathlib.Path(__file__).resolve().parents[1]
with tempfile.TemporaryDirectory() as d:
    trace=pathlib.Path(d)/"trace.json"
    subprocess.run([sys.executable,str(root/"scripts/transport_test.py"),str(trace)],cwd=root,check=True)
    frames=json.loads(trace.read_text())
assert len(frames)==5
for step in frames:
    if step["label"].startswith(("3 /","4 /")):
        selected=next(m for m in step["state"]["lab"]["messages"] if m["reportKey"]=="demo-lab-a1b2c3d4" and m["revision"]==2)
    elif step["label"].startswith("5 /"):
        selected=next(m for m in step["state"]["lab"]["messages"] if m["reportKey"]=="demo-lab-deadbeef")
    else:
        selected=next(m for m in step["state"]["lab"]["messages"] if m["reportKey"]=="demo-lab-a1b2c3d4" and m["revision"]==1)
    step["focus"]=selected["messageId"]

assets=root/"wwwroot"
html=(assets/"transport.html").read_text().replace('href="./"','href="#"')
html=html.replace('<a class="secondary inbox-link" href="#">Lab inbox</a>','')
for css in ["style.css","transport.css"]:
    html=html.replace(f'<link rel="stylesheet" href="{css}">',"<style>\n"+(assets/css).read_text()+"\n</style>")
trace_json=json.dumps(frames,ensure_ascii=False,separators=(",",":")).replace("<","\\u003c")
html=html.replace('<script defer src="transport-app.js"></script>',"<script>window.LABRELAY_TRANSPORT_RECORDING="+trace_json+";</script>")
html=html.replace("</body>","<script>\n"+(assets/"transport-app.js").read_text()+"\n</script>\n</body>")
html=html.replace("Two independent services, real HTTP calls, separate SQLite databases. No connection to a clinical system.",
    "Read-only recording of two local .NET processes over HTTP. Times shown are the recorded UTC timestamps.")
(root/"docs/resilience.html").write_text(html,encoding="utf-8")
print("Written docs/resilience.html from the verified two-process integration run.")
