"""Checks the add-in's part placement against the STEP library geometry.

For every part the page exported (frames.json from PaneTest), the STEP file's vertices are placed the way
StackExport.Transform places them in SolidWorks (move to z; a flipped part is turned over and spans z..z+h), and then:
  - a bolt must end at the tip the page draws, with its head above the page's bearing face;
  - a nut or washer must have its bearing face where the page puts it: the top face at z for a part below the plates,
    the bottom face at z+h for a flipped part above them;
  - a directional part (flange nut, conical washer, nyloc...) must have its wider end towards the plates.
A library file that is taller or shorter than the page's own table only gets a note: placement is still right, the
difference is in the site's data.
Usage: python -I frame_check.py frames.json <site step folder>
"""
import json
import math
import re
import sys
import gzip
from pathlib import Path

TOL = 0.05  # mm


def vertices(step: Path) -> list[tuple[float, float, float]]:
    gz = Path(str(step) + ".gz")   # threaded bolts ship as x.step.gz
    text = gzip.decompress(gz.read_bytes()).decode(errors="replace") if not step.exists() and gz.exists() else step.read_text(errors="replace")
    points = {m.group(1): tuple(float(v) for v in m.group(2).split(","))
              for m in re.finditer(r"#(\d+)\s*=\s*CARTESIAN_POINT\s*\(\s*'[^']*'\s*,\s*\(([^)]*)\)\s*\)", text)}
    refs = re.findall(r"VERTEX_POINT\s*\(\s*'[^']*'\s*,\s*#(\d+)\s*\)", text)
    return [points[r] for r in refs if r in points]


def placed(part: dict, pts: list) -> list[tuple[float, float]]:
    """(z, radius) of each vertex after the add-in's transform."""
    z, h = part["z"], part["h"]
    return [((z + h - p[2]) if part["flip"] else (z + p[2]), math.hypot(p[0], p[1])) for p in pts]


def main() -> int:
    cases = json.loads(Path(sys.argv[1]).read_text())
    root = Path(sys.argv[2])
    fails = checks = 0
    notes: list[str] = []
    for case in cases:
        parts = case["parts"]
        bolt_seen = any(p["bolt"] for p in parts)
        for k, part in enumerate(parts):
            pts = placed(part, vertices(root / part["path"]))
            lo, hi = min(p[0] for p in pts), max(p[0] for p in pts)
            label = f'{case["title"]:<12} {part["path"]:<26}'
            if part["bolt"] and part["tip"] is None:
                # A blind rivet: the page draws it set, the file shows it loose with its pull mandrel, so only the head
                # (the widest section) must sit between the page's dome top and the bearing face.
                r_max = max(r for _, r in pts)
                head = [zz for zz, r in pts if r > r_max - 1e-6]
                ok = min(head) > part["top"] - TOL and max(head) < part["z"] + TOL
                msg = f"rivet head {min(head):.2f}..{max(head):.2f}, page draws it in {part['top']:.2f}..{part['z']:.2f}"
            elif part["bolt"]:
                ok = abs(hi - part["tip"]) < TOL and lo < part["z"] + TOL
                msg = f"bolt spans {lo:.2f}..{hi:.2f}, page draws {part['top']:.2f}..{part['tip']:.2f}"
                if ok and abs(lo - part["top"]) >= TOL:
                    notes.append(f"{part['path']}: head is {part['z'] - lo:.2f} mm high in the STEP file, {part['z'] - part['top']:.2f} mm on the page")
            else:
                end = part["z"] + part["h"]
                face_ok = abs(hi - end) < TOL if part["flip"] else abs(lo - part["z"]) < TOL
                ok = face_ok
                msg = f"spans {lo:.2f}..{hi:.2f}, page slot {part['z']:.2f}..{end:.2f}"
                if ok and abs((hi - lo) - part["h"]) >= TOL:
                    notes.append(f"{part['path']}: {hi - lo:.2f} mm high in the STEP file, {part['h']:.2f} mm on the page")
                band = max(part["h"] * 0.2, 0.2)
                r_top = max(r for zz, r in pts if zz <= lo + band)
                r_bot = max(r for zz, r in pts if zz >= hi - band)
                if abs(r_top - r_bot) > 0.3:
                    # Parts placed before the plates (flipped) bear on the plate below them; the rest bear upwards.
                    wide_down = r_bot > r_top
                    want_down = part["flip"]
                    ok = ok and wide_down == want_down
                    msg += f", wide end {'down' if wide_down else 'up'} (plates are {'below' if want_down else 'above'})"
            checks += 1
            fails += not ok
            print(("ok    " if ok else "FAIL  ") + label + msg)
        if not bolt_seen:
            print("note  " + case["title"] + ": no bolt STEP; " + "; ".join(case["missing"]))
    for n in sorted(set(notes)):
        print("note  " + n)
    print(f"{checks} frame checks, {fails} failed.")
    return 1 if fails else 0


if __name__ == "__main__":
    sys.exit(main())
