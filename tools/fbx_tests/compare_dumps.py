"""Compare two --dump-fbx outputs (DLL vs Blender) mesh by mesh.

usage: python compare_dumps.py <dll.txt> <blender.txt>
"""
import sys
from collections import Counter

FIELDS = ['x', 'y', 'z', 'nx', 'ny', 'nz', 'u', 'v', 'u2', 'v2']
BYTES = ['i1', 'i2', 'i3', 'i4', 'w1', 'w2', 'w3', 'w4']


def load(path):
    meshes = {}
    cur = None
    with open(path, encoding='utf-8') as fh:
        for line in fh:
            line = line.rstrip('\n')
            if line.startswith('MESH '):
                cur = {'name': line[5:], 'hdr': {}, 'v': [], 'f': []}
                meshes[cur['name']] = cur
            elif line.startswith('v '):
                p = line[2:].split(' ')
                cur['v'].append(tuple(float(t) for t in p[:10]) + tuple(int(t) for t in p[10:]))
            elif line.startswith('f '):
                cur['f'].append(tuple(int(t) for t in line[2:].split(' ')))
            else:
                k, _, val = line.partition(' ')
                cur['hdr'][k] = val
    return meshes


def main(a_path, b_path):
    A, B = load(a_path), load(b_path)
    print(f"meshes: dll={len(A)} blender={len(B)}")
    for n in sorted(set(A) | set(B)):
        if n not in A or n not in B:
            print(f"\n## {n}: only in {'dll' if n in A else 'blender'}")
            continue
        a, b = A[n], B[n]
        print(f"\n## {n}")
        for k in sorted(set(a['hdr']) | set(b['hdr'])):
            if k == 'matrix':
                ma = a['hdr'].get(k, 'none').split()
                mb = b['hdr'].get(k, 'none').split()
                if ma == ['none'] or mb == ['none'] or len(ma) != len(mb):
                    same = ma == mb
                else:
                    same = max(abs(float(x) - float(y)) for x, y in zip(ma, mb)) < 1e-4
                print(f"  matrix: {'same' if same else 'DIFF'}" + ('' if same else f"\n    dll={ma}\n    bl ={mb}"))
                continue
            va, vb = a['hdr'].get(k), b['hdr'].get(k)
            print(f"  {k}: {'same' if va == vb else 'DIFF'} " + ('' if va == vb else f"dll=[{va}] blender=[{vb}]"))
        na, nb = len(a['v']), len(b['v'])
        fa, fb = len(a['f']), len(b['f'])
        print(f"  verts dll={na} blender={nb} | faces dll={fa} blender={fb}")
        # index-by-index comparison over the common range
        n_cmp = min(na, nb)
        maxd = {f: 0.0 for f in FIELDS}
        byte_diff = Counter()
        exact = 0
        for i in range(n_cmp):
            va, vb = a['v'][i], b['v'][i]
            if va == vb:
                exact += 1
            for j, f in enumerate(FIELDS):
                d = abs(va[j] - vb[j])
                if d > maxd[f]:
                    maxd[f] = d
            for j, f in enumerate(BYTES):
                if va[10 + j] != vb[10 + j]:
                    byte_diff[f] += 1
        print(f"  vertex-by-index: exact {exact}/{n_cmp}")
        print("  max abs diff: " + ", ".join(f"{f}={maxd[f]:.3g}" for f in FIELDS))
        if byte_diff:
            print(f"  bone byte mismatches: {dict(byte_diff)}")
        same_faces = sum(1 for x, y in zip(a['f'], b['f']) if x == y)
        print(f"  faces identical by index: {same_faces}/{min(fa, fb)}")
        # geometry check independent of vertex order: triangle positions
        def tri_set(m):
            out = Counter()
            for f in m['f']:
                out[tuple(sorted(tuple(round(c, 4) for c in m['v'][k][:3]) for k in f))] += 1
            return out
        ta, tb = tri_set(a), tri_set(b)
        print(f"  triangles matching by position (order-free): {sum((ta & tb).values())}/{max(fa, fb)}")
        # first differing vertex, for diagnosis
        for i in range(n_cmp):
            if a['v'][i] != b['v'][i]:
                print(f"  first diff at v{i}:\n    dll={a['v'][i]}\n    bl ={b['v'][i]}")
                break


if __name__ == '__main__':
    main(sys.argv[1], sys.argv[2])
