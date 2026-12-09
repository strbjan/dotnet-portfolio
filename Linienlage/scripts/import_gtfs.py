#!/usr/bin/env python3
"""Build a compact dated Vienna map from the official GTFS archive; stdlib only."""
import argparse, csv, datetime as dt, hashlib, io, json, math, sys, zipfile
from collections import defaultdict, Counter
from pathlib import Path

LINES = ("U1", "U2", "U3", "U4", "U6", "D", "1", "2")
COLORS = dict(zip(LINES, ("#e86a65","#bb8ee7","#f2aa66","#6cce98","#bd8f74","#73bed6","#74bed6","#74bed6")))
URL = "https://www.wienerlinien.at/ogd_realtime/doku/ogd/gtfs/gtfs.zip"
def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--date", type=dt.date.fromisoformat, default=dt.date.today())
    args = parser.parse_args()
    if args.archive.stat().st_size > 200_000_000: raise ValueError("Unexpected archive size.")
    day=args.date.strftime("%Y%m%d")
    z=zipfile.ZipFile(args.archive)
    def rows(name):
        with io.TextIOWrapper(z.open(name+".txt"),encoding="utf-8-sig",newline="") as f:
            yield from csv.DictReader(f)
    weekday=args.date.strftime("%A").lower()
    services={r["service_id"] for r in rows("calendar") if r[weekday]=="1" and r["start_date"]<=day<=r["end_date"]}
    for r in rows("calendar_dates"):
        if r["date"]==day:
            (services.add if r["exception_type"]=="1" else services.discard)(r["service_id"])
    routes={r["route_id"]:r["route_short_name"] for r in rows("routes") if r["route_short_name"] in LINES and r["route_type"] in ("0","1")}
    shapes=defaultdict(Counter); trips={}
    for r in rows("trips"):
        line=routes.get(r["route_id"])
        if line and r["service_id"] in services and r["shape_id"] and r["direction_id"]=="0":
            shapes[line][r["shape_id"]]+=1
            trips.setdefault(r["shape_id"],r["trip_id"])
    chosen={l:shapes[l].most_common(1)[0][0] for l in LINES if shapes[l]}
    assert len(chosen)==len(LINES), f"Missing coverage {set(LINES)-set(chosen)}"
    tripmap={trips[s]:l for l,s in chosen.items()}
    coords=defaultdict(list)
    for r in rows("shapes"):
        if r["shape_id"] in chosen.values():
            coords[r["shape_id"]].append((int(r["shape_pt_sequence"]), float(r["shape_pt_lon"]), float(r["shape_pt_lat"])))
    stops={r["stop_id"]:r for r in rows("stops")}
    byline=defaultdict(list); rawstops=defaultdict(list)
    for r in rows("stop_times"):
        line=tripmap.get(r["trip_id"])
        if not line: continue
        st=stops[r["stop_id"]]; bits=r["stop_id"].split(":")
        if len(bits)<3 or bits[1]!="49" or not bits[2].isdigit(): continue
        diva=int(bits[2])+60_200_000
        rawstops[diva].append((st["stop_name"],float(st["stop_lon"]),float(st["stop_lat"]),line))
        byline[line].append((int(r["stop_sequence"]),diva))
    def xy(lon,lat):
        return [round(42+(lon-16.24)*2720,1),round(44+(48.32-lat)*4150,1)]
    def simplify(seq,error=.85):
        if len(seq)<=2: return seq
        def distance(p,a,b):
            dx=b[0]-a[0];dy=b[1]-a[1]
            t=min(1,max(0,((p[0]-a[0])*dx+(p[1]-a[1])*dy)/(dx*dx+dy*dy))) if dx or dy else 0
            return math.hypot(p[0]-a[0]-t*dx,p[1]-a[1]-t*dy)
        v,i=max((distance(p,seq[0],seq[-1]),i) for i,p in enumerate(seq[1:-1],1))
        return simplify(seq[:i+1],error)[:-1]+simplify(seq[i:],error) if v>error else [seq[0],seq[-1]]
    data={"date":str(args.date),"source":URL,"sha256":hashlib.file_digest(args.archive.open("rb"),"sha256").hexdigest(),
          "lines":[{"id":l,"color":COLORS[l],"points":simplify([xy(x,y) for _,x,y in sorted(coords[chosen[l]])]),
                    "stops":list(dict.fromkeys(d for _,d in sorted(byline[l])))} for l in LINES],
          "stations":[{"id":d,"name":v[0][0],"point":xy(sum(x for _,x,_,_ in v)/len(v),sum(y for _,_,y,_ in v)/len(v)),
                       "lines":[l for l in LINES if l in {r[3] for r in v}]} for d,v in sorted(rawstops.items())]}
    assert len(data["stations"])>100 and all(len(l["stops"])>10 for l in data["lines"])
    args.output.parent.mkdir(exist_ok=True,parents=True)
    args.output.write_text(json.dumps(data,ensure_ascii=False,separators=(",",":"))+"\n",encoding="utf-8")
    print(f"{len(data['lines'])} lines, {len(data['stations'])} stations",file=sys.stderr)
if __name__=="__main__":main()
