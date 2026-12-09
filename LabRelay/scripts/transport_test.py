#!/usr/bin/env python3
"""Exercise two real processes; optional output captures the checked trace."""
import json
import os
import pathlib
import socket
import subprocess
import tempfile
import time
import urllib.error
import urllib.request
import sys

ROOT=pathlib.Path(__file__).resolve().parents[1]
DOTNET=os.environ.get("DOTNET","dotnet")
with socket.socket() as a,socket.socket() as b:
    a.bind(("127.0.0.1",0));b.bind(("127.0.0.1",0))
    LAB=f"http://127.0.0.1:{a.getsockname()[1]}"
    PRACTICE=f"http://127.0.0.1:{b.getsockname()[1]}"
subprocess.run([DOTNET,"build","--nologo"],cwd=ROOT,check=True)
processes={}
cases=[]

def req(root,route,post=False):
    request=urllib.request.Request(root+route,data=b"{}" if post else None,headers={"Content-Type":"application/json"})
    try:
        response=urllib.request.urlopen(request,timeout=4)
    except urllib.error.HTTPError as err:
        response=err
    with response:
        payload=response.read()
        return response.status,json.loads(payload) if payload else None

def until(fn,timeout=12):
    last=None
    for _ in range(round(timeout/.085)):
        try:
            last=fn()
            if last:return last
        except (OSError,ValueError):
            last=None
        time.sleep(.085)
    raise AssertionError(f"condition not met: {getattr(fn,'__name__',fn)} ({last})")

def start(role,workspace):
    addr=LAB if role=="lab" else PRACTICE
    p=subprocess.Popen([DOTNET,"bin/Debug/net10.0/LabRelay.dll","--urls",addr],cwd=ROOT,
         stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL,
         env={**os.environ,"LABRELAY_ROLE":role,"LABRELAY_DB":str(workspace/(role+".db")),"LABRELAY_PRACTICE_URL":PRACTICE+"/"})
    processes[role]=p
    until(lambda:req(addr,"/health")[0]==200)

def stop(role):
    p=processes.pop(role,None)
    if p:
        p.terminate()
        try:p.wait(timeout=8)
        except subprocess.TimeoutExpired:p.kill();p.wait(timeout=8)

def snapshot():
    return req(LAB,"/api/transport")[1]
def matching(key,revision):
    return next((m for m in snapshot()["lab"]["messages"] if m["reportKey"]==key and m["revision"]==revision),None)
def when(key,revision,pred):
    m=matching(key,revision)
    return m if m and pred(m) else None
def applications(key):
    return [x for x in req(PRACTICE,"/practice/state")[1]["applications"] if x["reportKey"]==key]

def capture(label):
    cases.append({"label":label,"state":snapshot()})

def submit(batch,version="final"):
    status,payload=req(LAB,f"/api/transport/scenarios/{batch}/{version}",True)
    assert status in (200,201), (status,payload)
    return payload

def mode(value):assert req(LAB,"/api/transport/fault/"+value,True)[0]==204
def expedite(row):
    assert req(LAB,"/api/transport/retry/"+row["messageId"],True)[0] in (204,409)

with tempfile.TemporaryDirectory() as work:
    path=pathlib.Path(work)
    try:
        start("practice",path);start("lab",path)
        mode("offline")
        key="demo-lab-a1b2c3d4"
        assert submit("a1b2c3d4")["outcome"]=="accepted"
        queued=until(lambda:when(key,1,lambda m:m["state"]=="retry"))
        initial_id=queued["messageId"]
        capture("1 / Practice offline: accepted locally, waiting for retry")
        assert not applications(key)
        stop("lab");start("lab",path)
        assert matching(key,1)["messageId"]==initial_id
        mode("online")
        expedite(matching(key,1))
        until(lambda:when(key,1,lambda m:m["state"]=="delivered"))
        assert len(applications(key))==1
        capture("2 / Lab restarted and practice is online: original arrives")

        mode("drop-next-ack")
        assert submit("a1b2c3d4","corrected")["revision"]==2
        retry=until(lambda:when(key,2,lambda m:m["state"]=="retry"))
        assert "No acknowledgement" in retry["result"]
        assert len(applications(key))==2
        assert [x for x in applications(key) if x["revision"]==2][0]["duplicateAcks"]==0
        capture("3 / Correction committed; acknowledgement never arrived")
        stop("practice");start("practice",path)
        expedite(matching(key,2))
        done=until(lambda:when(key,2,lambda m:m["state"]=="delivered"))
        got=[x for x in applications(key) if x["revision"]==2]
        assert len(got)==1 and got[0]["duplicateAcks"]==1
        assert "no second application" in done["result"]
        assert submit("a1b2c3d4","corrected")["outcome"]=="duplicate"
        assert len([m for m in snapshot()["lab"]["messages"] if m["reportKey"]==key])==2
        capture("4 / Retried after receiver restart: acknowledged, no second application")

        mode("reject")
        submit("deadbeef")
        dead=until(lambda:when("demo-lab-deadbeef",1,lambda m:m["state"]=="dead"))
        assert dead["attempts"]==1 and not applications("demo-lab-deadbeef")
        mode("online");expedite(dead)
        until(lambda:when("demo-lab-deadbeef",1,lambda m:m["state"]=="delivered"))
        assert len(applications("demo-lab-deadbeef"))==1
        capture("5 / Permanent rejection recovered by operator replay")

        mode("offline");submit("facecafe");submit("facecafe","corrected")
        for i in range(1,5):
            current=until(lambda:when("demo-lab-facecafe",1,lambda m:m["attempts"]>=i and m["state"] in ("retry","dead")))
            if i<4 and current["state"]!="dead":expedite(current)
        assert current["state"]=="dead"
        assert matching("demo-lab-facecafe",2)["attempts"]==0,"Revision 2 must wait behind revision 1"
        mode("online");expedite(current)
        until(lambda:when("demo-lab-facecafe",2,lambda m:m["state"]=="delivered"))
        assert sorted(x["revision"] for x in applications("demo-lab-facecafe"))==[1,2]

        mode("drop-next-ack")
        submit("c0ffeefe")
        crash_key="demo-lab-c0ffeefe"
        until(lambda:applications(crash_key))
        unconfirmed=matching(crash_key,1)
        assert unconfirmed["state"]=="sending","Kill the sender before it can record the HTTP timeout"
        sender=processes.pop("lab")
        sender.kill();sender.wait(timeout=8)
        start("lab",path)
        replayed=until(lambda:when(crash_key,1,lambda m:m["state"]=="delivered"))
        assert replayed["attempts"]==2
        assert any(a["messageId"]==replayed["messageId"] and a["outcome"]=="lease-expired"
                   for a in snapshot()["lab"]["attempts"])
        assert len(applications(crash_key))==1 and applications(crash_key)[0]["duplicateAcks"]==1

        stop("practice")
        submit("bad0feed")
        no_socket=until(lambda:when("demo-lab-bad0feed",1,lambda m:m["state"]=="retry"))
        assert any(a["messageId"]==no_socket["messageId"] and a["outcome"]=="connection-error"
                   for a in snapshot()["lab"]["attempts"])
        start("practice",path);expedite(no_socket)
        until(lambda:when("demo-lab-bad0feed",1,lambda m:m["state"]=="delivered"))
        assert len(applications("demo-lab-bad0feed"))==1
    finally:
        stop("lab");stop("practice")
if len(sys.argv)>1:
    pathlib.Path(sys.argv[1]).write_text(json.dumps(cases,ensure_ascii=False),encoding="utf-8")
print("PASS: HTTP 503 and stopped receiver, restart persistence, lost ACK after commit, sender crash and lease recovery, DLQ and ordered replay.")
