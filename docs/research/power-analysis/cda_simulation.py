#!/usr/bin/env python3
"""Simulated check of the CdA method in docs/power-analysis-plan.md (stdlib only; synthetic rides, no rider data).

Rides a 250 m velodrome with a known CdA, records it the way VeloTime sees it (exact passings of 5 loops, 1 Hz power with
noise), then runs the planned block search, gates and estimate, and reports what each scenario gives.
"""
import math, random, statistics as st

LAP, R, H = 250.0, 23.0, 1.1                     # black line, bend radius, centre-of-mass height (m)
BEND = math.pi * R; STRAIGHT = LAP / 2 - BEND
LOOPS = [0, 50, 110, 150, 235]
M, CRR, ETA, RHO, G = 85.0, 0.0025, 0.98, 1.19, 9.81

def bend(d): return (d % (LAP / 2)) >= STRAIGHT

def lean(v):
    th = math.atan(v * v / (R * G))
    for _ in range(8):                            # the centre of mass runs inside the wheels
        r = R - H * math.sin(th); vc = v * r / R; th = math.atan(vc * vc / (r * G))
    return vc, 1 / math.cos(th)                   # centre-of-mass speed, load factor

def demand(v, d, cda, crr=CRR, rho=RHO, m=M):     # wheel power (W), steady
    vc, load = lean(v) if bend(d) else (v, 1.0)
    return 0.5 * rho * cda * vc ** 3 + crr * m * G * load * v

def ride(laps, speed, cda, noise=0.04, meter=1.0, line=1.0, power_jitter=0.0, seed=0):
    """speed(lap), cda(lap): targets. line > 1: rides above the black line. Returns passings [(t, loop distance)], power 1 Hz."""
    rnd = random.Random(seed); t = d = 0.0; dt = 0.02
    v = speed(0) * line; out, acc, n, power = [(0.0, 0.0)], 0.0, 0, []
    targets = [k * LAP + x for k in range(laps + 1) for x in LOOPS][1:]; i = 0
    jit = 0.0
    while i < len(targets) and targets[i] <= laps * LAP:
        lap = d / LAP; goal = speed(lap) * line
        if n == 0: jit = rnd.gauss(0, power_jitter)
        p = demand(v, d, cda(lap)) + M * v * (goal - v) * 0.4 + jit * 300   # rider steers towards the target speed
        p = max(p, 0)
        a = (p - demand(v, d, cda(lap))) / (M * v)
        v += a * dt; d += v * dt / line; t += dt
        acc += p / ETA; n += 1
        if n == 50: power.append(max(0, acc / 50 * meter * (1 + rnd.gauss(0, noise)))); acc = 0.0; n = 0
        while i < len(targets) and d >= targets[i]:
            out.append((t - (d - targets[i]) * line / v + rnd.gauss(0, 0.002), targets[i])); i += 1
    return out, power

def lap_rows(passings, power, crr=CRR, eta=ETA, rho=RHO, m=M, use_lean=True):
    """Per lap: mean speed, mean power, CdA from the energy balance (kinetic energy corrected)."""
    at = {round(d): t for t, d in passings}; laps = int(passings[-1][1] // LAP); rows = []
    def seg_speeds(k):
        pts = [(at[round(k * LAP + x)], k * LAP + x) for x in LOOPS] + [(at[round((k + 1) * LAP)], (k + 1) * LAP)]
        return [((b[1] - a[1]) / (b[0] - a[0]), b[0] - a[0], a[1]) for a, b in zip(pts, pts[1:])]
    def energy(a, b):                              # integrate the 1 Hz power between two passing times
        return sum(p * max(0, min(b, s + 1) - max(a, s)) for s, p in enumerate(power))
    vs = [LAP / (at[(k + 1) * LAP] - at[k * LAP]) for k in range(laps)]
    for k in range(laps):
        t0, t1 = at[k * LAP], at[(k + 1) * LAP]
        air = roll = 0.0
        for frac in range(50):
            d = (frac + 0.5) * LAP / 50; v = vs[k]
            vc, load = lean(v) if (use_lean and bend(d)) else (v, 1.0)
            step = (t1 - t0) / 50; air += 0.5 * rho * vc ** 3 * step; roll += crr * m * G * load * v * step
        v0 = (vs[k - 1] + vs[k]) / 2 if k else vs[k]; v1 = (vs[k] + vs[k + 1]) / 2 if k + 1 < laps else vs[k]
        dke = 0.5 * m * (v1 ** 2 - v0 ** 2); e = energy(t0, t1)
        rows.append(dict(v=vs[k], p=e / (t1 - t0), work=eta * e - roll - dke, air=air, cda=(eta * e - roll - dke) / air))
    return rows

MIN_LAPS, V_CV, P_CV, CDA_CV, HALVES = 6, 0.015, 0.05, 0.05, 0.04
def cv(x): return st.pstdev(x) / st.mean(x)
def stable(b):
    h = len(b) // 2; est = lambda r: sum(x["work"] for x in r) / sum(x["air"] for x in r)
    return (cv([x["v"] for x in b]) <= V_CV and cv([x["p"] for x in b]) <= P_CV and cv([x["cda"] for x in b]) <= CDA_CV
            and abs(est(b[:h]) / est(b[-h:]) - 1) <= HALVES)
def blocks(rows):
    out, i = [], 0
    while i + MIN_LAPS <= len(rows):
        n = MIN_LAPS
        if not stable(rows[i:i + n]): i += 1; continue
        while i + n < len(rows) and stable(rows[i:i + n + 1]): n += 1
        b = rows[i:i + n]; out.append((i, n, sum(x["work"] for x in b) / sum(x["air"] for x in b))); i += n
    return out

KMH = 1 / 3.6
S = {
 "steady solo, 45 km/h":            (24, lambda l: 45 * KMH, lambda l: 0.23, {}),
 "steady solo, uneven power":       (24, lambda l: (45 + 0.5 * math.sin(l)) * KMH, lambda l: 0.23, dict(power_jitter=.12)),
 "speed drifts 45 to 48 km/h":      (24, lambda l: (45 + 3 * l / 24) * KMH, lambda l: 0.23, {}),
 "paceline, 2 laps front, 6 behind":(24, lambda l: 45 * KMH, lambda l: 0.23 if l % 8 < 2 else 0.14, {}),
 "on a wheel all the way":          (24, lambda l: 45 * KMH, lambda l: 0.14, {}),
 "position change halfway":         (24, lambda l: 45 * KMH, lambda l: 0.23 if l < 12 else 0.26, {}),
 "alternating position each 3 laps":(24, lambda l: 45 * KMH, lambda l: 0.23 if l % 6 < 3 else 0.26, {}),
 "2 % above the black line":        (24, lambda l: 45 * KMH, lambda l: 0.23, dict(line=1.02)),
}
if __name__ == "__main__":
    print("Scenario: true CdA -> blocks found over 40 rides each (mean count, laps, mean CdA, sd between blocks)")
    for name, (n, sp, cd, kw) in S.items():
        found = [blocks(lap_rows(*ride(n, sp, cd, seed=s, **kw))) for s in range(40)]
        flat = [b for f in found for b in f]
        print(f"  {name:34s}", f"{len(flat)/40:.1f} blocks" + (f", {st.mean(b[1] for b in flat):.0f} laps, CdA {st.mean(b[2] for b in flat):.3f} sd {st.pstdev([b[2] for b in flat]):.4f}, range {min(b[2] for b in flat):.3f}-{max(b[2] for b in flat):.3f}" if flat else ""))
    print("Repeatability by block length (steady solo), sd of CdA in % over 200 rides")
    for n in (2, 4, 6, 8, 12):
        e = []
        for s in range(200):
            r = lap_rows(*ride(n + 2, lambda l: 45 * KMH, lambda l: .23, seed=1000 + s))[1:-1]
            e.append(sum(x["work"] for x in r) / sum(x["air"] for x in r))
        print(f"  {n:2d} laps: {100*st.pstdev(e)/st.mean(e):.2f} %")
    print("What a wrong input does to CdA (steady solo, 12 laps, no noise), % change")
    for kmh in (35, 45, 55):
        def run(**k):
            meter = k.pop("meter", 1.0); line = k.pop("line", 1.0)
            r = lap_rows(*ride(14, lambda l: kmh * KMH, lambda l: .23, noise=0, meter=meter, line=line), **k)[1:-1]
            return sum(x["work"] for x in r) / sum(x["air"] for x in r)
        base = run()
        cases = {"power meter +1 %": dict(meter=1.01), "air density +1 %": dict(rho=RHO * 1.01), "mass +5 kg": dict(m=M + 5),
                 "Crr +0.0005": dict(crr=CRR + .0005), "drivetrain 97 % not 98 %": dict(eta=.97),
                 "1 % above the black line": dict(line=1.01), "bends ignored (no lean)": dict(use_lean=False)}
        print(f"  {kmh} km/h: recovered {base:.4f} of 0.2300; " + "; ".join(f"{k} {100*(run(**v)/base-1):+.1f}" for k, v in cases.items()))
