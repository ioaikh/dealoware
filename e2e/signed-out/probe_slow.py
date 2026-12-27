"""Throwaway: for each slow test, what the machine and the app did meanwhile."""
import json, re, sys
from datetime import datetime, timezone
from pathlib import Path
from collections import Counter, defaultdict

work = Path(sys.argv[1])
tests = [json.loads(l) for l in (work / "durations.jsonl").read_text().splitlines()] if (work / "durations.jsonl").exists() else []
longs = [t for t in tests if "Add a service default" in t["title"]]
if not longs:
    sys.exit("no durations")
med = sorted(t["end"] - t["start"] for t in longs)[len(longs) // 2]
slow = longs[1:4] if len(longs) <= 30 else [t for t in longs[1:] if t["end"] - t["start"] > med * 1.35]
print("PROBE durations", " ".join(f"{(t['end']-t['start'])/1000:.1f}{'' if t['status']=='passed' else '!'+t['status']}" for t in longs))
print(f"PROBE {len(longs)} repeats, median {med:.0f} ms, slow {len(slow)}")

def when(text):
    text = text.replace("Z", "+00:00")
    text = re.sub(r"(\.\d{6})\d+", r"\1", text)
    return datetime.fromisoformat(text).timestamp() * 1000

lines = []
for l in (work / "api.log").open(encoding="utf-8", errors="replace"):
    try:
        d = json.loads(l)
        lines.append((when(d["Time"]), d.get("Level"), d.get("Category", ""), d.get("Message", "")))
    except Exception:
        continue
print("PROBE log lines", len(lines))
sampler = [l.rstrip("\n") for l in (work / "sampler.log").open(errors="replace")] if (work / "sampler.log").exists() else []

def commands(a, b):
    out = []
    for t, level, cat, msg in lines:
        if a <= t <= b:
            m = re.match(r"Executed DbCommand \(([\d,]+)ms\)", msg)
            if m:
                out.append((t, int(m[1].replace(",", "")), " ".join(msg.split("CommandTimeout=", 1)[-1].split("]", 1)[-1].split())[:150]))
    return out

def describe(name, a, b):
    print(f"==== {name} {datetime.fromtimestamp(a/1000, timezone.utc):%H:%M:%S} to {datetime.fromtimestamp(b/1000, timezone.utc):%H:%M:%S} ({(b-a)/1000:.1f} s)")
    cs = commands(a, b)
    print("  commands", len(cs), "total ms", sum(c[1] for c in cs), "over 50 ms", sum(c[1] > 50 for c in cs))
    by = defaultdict(list)
    for t, ms, sql in cs:
        by[sql[:90]].append(ms)
    for sql, v in sorted(by.items(), key=lambda kv: -sum(kv[1]))[:12]:
        print(f"    {sum(v):6d} ms in {len(v):4d}, most {max(v):5d}: {sql}")
    rq = []
    for t, level, cat, msg in lines:
        if a <= t <= b and "Hosting.Diagnostics" in cat:
            m = re.match(r"Request finished \S+ (\S+) \S*?(/\S*) - (\d+).* ([\d.,]+)ms", msg)
            if m:
                rq.append((float(m[4].replace(",", "")), m[1], re.sub(r"[0-9a-f-]{36}", "{id}", m[2]), m[3]))
    group = defaultdict(list)
    for ms, m, p, s in rq:
        group[m + " " + p].append(ms)
    for k, v in sorted(group.items(), key=lambda kv: -sum(kv[1]))[:12]:
        print(f"    request {k}: {len(v)}, median {sorted(v)[len(v)//2]:.0f} ms, most {max(v):.0f} ms")
    others = Counter((level, cat, msg[:110]) for t, level, cat, msg in lines if a <= t <= b and "Command" not in cat and "Hosting.Diag" not in cat and "EndpointMiddleware" not in cat)
    for (level, cat, msg), n in others.most_common(8):
        print(f"    log {n} x {level} {cat}: {msg}")
    for l in sampler:
        m = re.match(r"(\d+) ", l)
        if m and a - 2000 <= int(m[1]) * 1000 <= b + 2000:
            print("    " + datetime.fromtimestamp(int(m[1]), timezone.utc).strftime("%H:%M:%S ") + l.split(" ", 1)[1][:260])

# the whole time of the repeats, in one line each
first, last = longs[0]["start"], longs[-1]["end"]
ms = sorted(c[1] for c in commands(first, last))
if ms:
    print(f"PROBE commands {len(ms)}: median {ms[len(ms)//2]} ms, 95% {ms[int(len(ms)*.95)]} ms, 99% {ms[int(len(ms)*.99)]} ms, most {ms[-1]} ms, over 50 ms {sum(m > 50 for m in ms)}, over 500 ms {sum(m > 500 for m in ms)}")
io, disk = [], []
for l in sampler:
    m = re.match(r"(\d+) io=avg10=([\d.]+)", l)
    if m and first <= int(m[1]) * 1000 <= last:
        io.append(float(m[2]))
        disk.append([(int(a), int(b)) for a, b in re.findall(r":w\d+,wms(\d+),sect(\d+)", l)])
if io:
    print(f"PROBE io pressure avg10: median {sorted(io)[len(io)//2]:.1f}, most {max(io):.1f}; samples with systemd-coredump running {sum('coredum' in l for l in sampler)}")
    print("PROBE disk over the repeats, (ms of write wait, MB written) per disk:", [(b[0] - a[0], (b[1] - a[1]) // 2048) for a, b in zip(disk[0], disk[-1])], "seconds", round((last - first) / 1000))

for i, t in enumerate(slow[:5]):
    describe(f"SLOW {i}", t["start"], t["end"])
normal = [t for t in longs if abs((t["end"] - t["start"]) - med) < med * 0.05]
if normal:
    t = normal[len(normal) // 2]
    describe("NORMAL", t["start"], t["end"])
