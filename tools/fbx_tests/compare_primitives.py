"""Compare two --dump-primitives outputs (FBX SDK vs Blender) group by group, vertex by vertex.

    python compare_primitives.py sdk.txt blender.txt
"""
import sys
import math


def load(path):
    groups, cur = [], None
    for line in open(path, encoding='utf-8'):
        line = line.rstrip('\n')
        if line.startswith('GROUP '):
            cur = {'name': line.split(' ', 2)[2], 'v': []}
            groups.append(cur)
        elif line.startswith('nPrimitives '):
            cur['head'] = line
        elif line.startswith('matrix '):
            cur['m'] = [float(x) for x in line.split()[1:]] if 'none' not in line else None
        elif line.startswith('v '):
            p = line.split()[1:]
            cur['v'].append(p)
    return groups


def ang(a, b):
    la = math.sqrt(sum(x * x for x in a)) or 1
    lb = math.sqrt(sum(x * x for x in b)) or 1
    return math.degrees(math.acos(max(-1, min(1, sum(x * y for x, y in zip(a, b)) / la / lb))))


A, B = load(sys.argv[1]), load(sys.argv[2])
print(f"groups: sdk={len(A)} blender={len(B)}")
for ga, gb in zip(A, B):
    print(f"\n## {ga['name']}" + ("" if ga['name'] == gb['name'] else f"   <> blender: {gb['name']}"))
    print(f"  head sdk    : {ga.get('head')}")
    if ga.get('head') != gb.get('head'):
        print(f"  head blender: {gb.get('head')}")
    if ga['m'] and gb['m']:
        md = max(abs(x - y) for x, y in zip(ga['m'], gb['m']))
        print(f"  matrix max diff {md:.3g}" + ("" if md < 1e-5 else f"\n    sdk={ga['m']}\n    bl ={gb['m']}"))
    n = min(len(ga['v']), len(gb['v']))
    pos = uv = uv2 = packed = col = 0
    nworst = tworst = 0.0
    for va, vb in zip(ga['v'][:n], gb['v'][:n]):
        fa = [float(x) for x in va[:10]] + [int(x) for x in va[10:15]] + [float(x) for x in va[15:]]
        fb = [float(x) for x in vb[:10]] + [int(x) for x in vb[10:15]] + [float(x) for x in vb[15:]]
        pos += all(abs(fa[i] - fb[i]) < 1e-6 for i in range(3))
        nworst = max(nworst, ang(fa[3:6], fb[3:6]))
        uv += abs(fa[6] - fb[6]) < 1e-5 and abs(fa[7] - fb[7]) < 1e-5
        uv2 += abs(fa[8] - fb[8]) < 1e-5 and abs(fa[9] - fb[9]) < 1e-5
        packed += fa[10] == fb[10]
        col += fa[11:15] == fb[11:15]
        if any(fa[15:18]) and any(fb[15:18]):
            tworst = max(tworst, ang(fa[15:18], fb[15:18]))
    print(f"  corners sdk={len(ga['v'])} blender={len(gb['v'])} | same: position={pos} uv={uv} uv2={uv2} "
          f"packed normal={packed} colour bytes={col} | normal worst {nworst:.2f}deg tangent worst {tworst:.2f}deg")
    if n and pos < n:
        i = next(i for i in range(n) if not all(abs(float(ga['v'][i][k]) - float(gb['v'][i][k])) < 1e-6 for k in range(3)))
        print(f"  first position diff at corner {i}: sdk={ga['v'][i][:3]} blender={gb['v'][i][:3]}")
    if n and col < n:
        i = next(i for i in range(n) if ga['v'][i][11:15] != gb['v'][i][11:15])
        print(f"  first colour diff at corner {i}: sdk={ga['v'][i][11:15]} blender={gb['v'][i][11:15]}")
