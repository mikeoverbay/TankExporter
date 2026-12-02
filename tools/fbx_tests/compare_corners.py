"""Order-free corner comparison of two --dump-fbx outputs.

Triangles are matched by their three positions; then each corner's UV, normal, UV2 and
bone bytes are compared. Also reports what makes the DLL split vertices
(position-only vs position+UV vs position+UV+normal uniqueness).
"""
import sys
import math
from collections import defaultdict

sys.path.insert(0, __import__('os').path.dirname(__file__))
from compare_dumps import load


def pkey(v):
    return (round(v[0], 4), round(v[1], 4), round(v[2], 4))


def angle(a, b):
    la = math.sqrt(sum(x * x for x in a)) or 1.0
    lb = math.sqrt(sum(x * x for x in b)) or 1.0
    d = sum(x * y for x, y in zip(a, b)) / (la * lb)
    return math.degrees(math.acos(max(-1.0, min(1.0, d))))


def tri_map(m):
    out = defaultdict(list)
    for f in m['f']:
        corners = sorted((m['v'][k] for k in f), key=pkey)
        out[tuple(pkey(c) for c in corners)].append(corners)
    return out


def main(a_path, b_path):
    A, B = load(a_path), load(b_path)
    for n in sorted(set(A) & set(B)):
        a, b = A[n], B[n]
        va = a['v']
        print(f"\n## {n}")
        print(f"  dll unique: pos={len({pkey(v) for v in va})} pos+uv={len({pkey(v) + (round(v[6],4), round(v[7],4)) for v in va})} "
              f"pos+uv+normal={len({pkey(v) + (round(v[6],4), round(v[7],4), round(v[3],3), round(v[4],3), round(v[5],3)) for v in va})} total={len(va)}")
        vb = b['v']
        print(f"  blender unique: pos={len({pkey(v) for v in vb})} pos+uv={len({pkey(v) + (round(v[6],4), round(v[7],4)) for v in vb})} total={len(vb)}")
        ta, tb = tri_map(a), tri_map(b)
        uv_bad = uv2_bad = bone_bad = 0
        n_bad = 0
        worst = 0.0
        corners = 0
        missing = 0
        for key, lst in ta.items():
            if key not in tb:
                missing += len(lst)
                continue
            for ca, cb in zip(lst, tb[key]):
                for x, y in zip(ca, cb):
                    corners += 1
                    if abs(x[6] - y[6]) > 1e-4 or abs(x[7] - y[7]) > 1e-4:
                        uv_bad += 1
                    if abs(x[8] - y[8]) > 1e-4 or abs(x[9] - y[9]) > 1e-4:
                        uv2_bad += 1
                    if x[10:] != y[10:]:
                        bone_bad += 1
                    ang = angle(x[3:6], y[3:6])
                    worst = max(worst, ang)
                    if ang > 1.0:
                        n_bad += 1
        print(f"  corners compared={corners} | uv mismatches={uv_bad} uv2 mismatches={uv2_bad} "
              f"bone mismatches={bone_bad} | normals >1deg off={n_bad} worst={worst:.2f}deg | dll triangles not in blender={missing}")


if __name__ == '__main__':
    main(sys.argv[1], sys.argv[2])
