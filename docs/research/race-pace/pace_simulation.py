#!/usr/bin/env python3
"""Forward pace model for docs/race-pace-plan.md (stdlib only; made-up riders, no rider data).

The physics of SteadyEfforts turned round: power, CdA, weight and air density in, time and laps out. Power follows the
critical power model, P(t) = CP + W'/t. Prints how much each input moves the time, what a standing start costs, and why a
prediction that starts from a known time hardly depends on the CdA.
"""
import math

LAP, R, H, G = 250.0, 23.0, 1.1, 9.81            # lap, bend radius, centre-of-mass height (m), gravity
CRR, ETA = 0.0025, 0.98                          # the constants of SteadyEfforts
BENDS = 2 * math.pi * R / LAP
RIDERS = {"club": (230, 15000, 0.27, 85), "strong": (330, 20000, 0.23, 85), "elite": (420, 26000, 0.20, 88)}  # CP, W', CdA, kg

def wheel_power(v, cda, rho, m):
    angle, centre = math.atan(v * v / (R * G)), v
    for _ in range(8):
        r = R - H * math.sin(angle); centre = v * r / R; angle = math.atan(centre * centre / (r * G))
    return (0.5 * rho * cda * (BENDS * centre ** 3 + (1 - BENDS) * v ** 3)
            + CRR * m * G * (BENDS / math.cos(angle) + 1 - BENDS) * v)

def solve(f, lo, hi):                            # f rises through zero
    for _ in range(50):
        mid = (lo + hi) / 2
        lo, hi = (mid, hi) if f(mid) < 0 else (lo, mid)
    return lo

def flying(metres, cp, w, cda, rho, m):
    t = metres / 12
    for _ in range(80):
        t = (t + metres / solve(lambda v: wheel_power(v, cda, rho, m) - ETA * (cp + w / t), 1, 30)) / 2
    return t

def standing(metres, cp, w, cda, rho, m, peak=3.0, burst=12.0, dt=0.02):
    """A hard start fading to even power, spending W' exactly. Returns the time and the lap times."""
    def ride(even):
        t, d, v, spent, marks = 0.0, 0.0, 0.5, 0.0, [0.0]
        while d < metres:
            p = even * (1 + (peak - 1) * max(0, 1 - t / burst))
            force = min(p * ETA / v, 350)        # what the legs can press from standstill
            v += (force - wheel_power(v, cda, rho, m) / v) / m * dt
            d += v * dt; t += dt; spent += (force * v / ETA - cp) * dt
            if d >= len(marks) * LAP: marks.append(t - (d - len(marks) * LAP) / v)
        return t - (d - metres) / v, marks, spent
    t, marks, _ = ride(solve(lambda e: ride(e)[2] - w, cp * 0.8, cp * 2.5))
    return t, [b - a for a, b in zip(marks, marks[1:])]

if __name__ == "__main__":
    print("Change in a flying time, %, and the exponent k in t2 = t1 * (rho2 / rho1)^k")
    for name, (cp, w, cda, m) in RIDERS.items():
        for metres in (1000, 3000, 4000):
            base = flying(metres, cp, w, cda, 1.195, m)
            pct = lambda *a: 100 * (flying(metres, *a) / base - 1)
            stand, laps = standing(metres, cp, w, cda, 1.195, m)
            k = lambda f: math.log(f(1.23) / f(1.195)) / math.log(1.23 / 1.195)
            print(f"{name:7}{metres} m  {base:6.1f} s  CdA +5 %: {pct(cp, w, cda * 1.05, 1.195, m):+.2f}  power +2 %: "
                  f"{pct(cp * 1.02, w * 1.02, cda, 1.195, m):+.2f}  density +1 %: {pct(cp, w, cda, 1.195 * 1.01, m):+.2f}  "
                  f"5 kg: {pct(cp, w, cda, 1.195, m + 5):+.2f}  k flying {k(lambda r: flying(metres, cp, w, cda, r, m)):.2f} "
                  f"standing {k(lambda r: standing(metres, cp, w, cda, r, m)[0]):.2f}  "
                  f"standing start {stand - base:+.1f} s, laps {' '.join(f'{x:.1f}' for x in laps[:3])} .. {laps[-1]:.1f}")
    cp, w, cda, m = RIDERS["strong"]
    print("\nStanding 4,000 m, strong rider, over the density range of one hall in a year")
    print("  " + "  ".join(f"{r:.3f}: {standing(4000, cp, w, cda, r, m)[0]:.1f} s" for r in (1.139, 1.170, 1.195, 1.215, 1.230)))
    print("\nStart from a known time at 1.195 with a wrong CdA, predict 1.150 (true: %.2f s)" % flying(4000, cp, w, cda, 1.150, m))
    known = flying(4000, cp, w, cda, 1.195, m)
    for error in (0.9, 1.0, 1.1):
        fitted = solve(lambda c: known - flying(4000, c, w, cda * error, 1.195, m), 100, 800)
        print(f"  CdA {error - 1:+.0%}: {flying(4000, fitted, w, cda * error, 1.150, m):.2f} s")
