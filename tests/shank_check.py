"""shank_check.py <step root>: every bolt/screw file (jc/, std/; rivets and rod skipped) has
  - its tip at the nominal length (z max = L, countersunk heads included: their L is overall),
  - a true cylindrical shank at the nominal diameter (a CYLINDRICAL_SURFACE of radius d/2 on z > 0, nothing wider),
  - no cone on the shank longer than the tip chamfer (a 'tapered thread'), countersunk heads excepted; a smooth shank
    (no modelled thread) has no cone at all: one cylinder to a square end (user's rule, no taper).
A modelled thread (B-spline faces) must stay inside d/2 as well. Exit code 1 if any file fails."""
import os, re, sys

TOL = 0.02


def faces(text):
    ent = {m.group(1): m.group(2) for m in re.finditer(r"#(\d+)\s*=\s*(.*?);\s*(?=#\d+\s*=|ENDSEC)", text, re.S)}
    refs = lambda s: re.findall(r"#(\d+)", s)

    def pt(i):
        return [float(x) for x in re.search(r"\(([^()]*)\)\s*\)\s*$", ent[i]).group(1).split(",")]

    def verts(i, seen):
        out = []
        for r in refs(ent[i]):
            if r in seen: continue
            seen.add(r); e = ent.get(r, "")
            if e.startswith("VERTEX_POINT"):
                out.append(pt(refs(e)[0]))
            elif re.match(r"(FACE_BOUND|FACE_OUTER_BOUND|EDGE_LOOP|ORIENTED_EDGE|EDGE_CURVE)", e):
                out += verts(r, seen)
        return out
    for i, e in ent.items():
        if e.startswith("ADVANCED_FACE"):
            s = ent[refs(e)[-1]]
            kind = s.split("(")[0].strip() or "COMPLEX"
            radius = float(re.findall(r"(-?[\d.]+(?:E-?\d+)?)\s*\)\s*$", s)[0]) if kind == "CYLINDRICAL_SURFACE" else None
            yield kind, radius, verts(i, set())


def check(path, size, L, csk):
    d = float(size[1:]); errs = []
    text = open(path, encoding="latin-1").read()
    shank_r, thread_r, tip_cones, zmax = [], [], [], -1e9
    for kind, r, v in faces(text):                             # vertices only: B-spline control points lie off the surface
        if not v: continue
        zmax = max(zmax, max(p[2] for p in v))
        zs = [p[2] for p in v]; rs = [(p[0] ** 2 + p[1] ** 2) ** 0.5 for p in v]
        if max(zs) <= TOL: continue                            # head side (the head spans z <= 0)
        if kind == "CYLINDRICAL_SURFACE": shank_r.append(r)
        elif kind == "CONICAL_SURFACE" and not (csk and min(zs) < TOL):
            if abs(max(zs) - L) < TOL: tip_cones.append((min(zs), max(zs)))
            if max(zs) - min(zs) > (0.15 * d if abs(max(zs) - L) < TOL else 2.0):   # the 45 deg tip chamfer of an M24 runs 2.7 mm
                errs.append(f"cone on the shank z {min(zs):.2f}..{max(zs):.2f}")
        elif kind.startswith("B_SPLINE") or kind == "COMPLEX":   # below 0.06 d the under-head fillet flares past d/2
            thread_r += [r_ for r_, z in zip(rs, zs) if z > max(0.3, 0.06 * d)]
    if not thread_r and tip_cones: errs.append(f"smooth shank tapers at the tip z {tip_cones[0][0]:.2f}..{tip_cones[0][1]:.2f}")
    if abs(zmax - L) > TOL: errs.append(f"tip at z {zmax:.3f}, not {L:g}")
    if not shank_r: errs.append("no cylindrical shank face")
    elif max(shank_r) > d / 2 + TOL: errs.append(f"shank radius {max(shank_r):.3f} > d/2 {d / 2:g}")
    elif not thread_r and abs(max(shank_r) - d / 2) > TOL: errs.append(f"smooth shank radius {max(shank_r):.3f}, not d/2 {d / 2:g}")
    # 0.03: the vertex where tip chamfer, crest and helix meet is stored ~0.025 off on M20/M24 (the section is exact);
    # the SDK's oversize-crest bug is P/8, never under 0.0625
    if thread_r and max(thread_r) > d / 2 + 0.03: errs.append(f"thread crest radius {max(thread_r):.3f} > d/2 {d / 2:g}")
    return errs, bool(thread_r)


def main():
    root = sys.argv[1]; n = bad = threaded = 0
    for cat in ("std", "jc"):
        if not os.path.isdir(os.path.join(root, cat)): continue
        for key in sorted(os.listdir(os.path.join(root, cat))):
            if key in ("rivet", "rod"): continue
            for f in sorted(os.listdir(os.path.join(root, cat, key))):
                m = re.match(r"(M[\d.]+)x([\d.]+)\.step$", f)
                if not m: continue
                n += 1
                errs, th = check(os.path.join(root, cat, key, f), m.group(1), float(m.group(2)), key.startswith("csk"))
                threaded += th
                if errs:
                    bad += 1
                    if bad <= 40: print(f"FAIL  {cat}/{key}/{f}: " + "; ".join(errs))
    print(f"{n} bolt/screw files: {threaded} with a modelled thread, {n - threaded} smooth; {bad} failed")
    sys.exit(1 if bad else 0)


if __name__ == "__main__":
    main()
