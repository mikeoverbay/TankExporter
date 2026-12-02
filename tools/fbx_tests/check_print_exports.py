"""Check the OBJ / STL / 3MF written by --export-test (run with Blender for the OBJ part).

    blender --background --factory-startup --python check_print_exports.py -- <export_test folder> <tank>

  STL : triangle count, size in mm, lowest point at Z = 0, overall signed volume positive (outward).
  3MF : package parts present, every object's indices valid, each object on Z = 0 and facing outward
        (positive signed volume), no two objects overlapping on the bed, bed size used.
  OBJ : imported back into Blender; object and triangle counts compared with the FBX of the same run.
"""
import os
import sys
import struct
import zipfile
import xml.etree.ElementTree as ET

folder, tank = sys.argv[sys.argv.index('--') + 1:][:2]


def signed_volume(pts, tris):
    n = len(pts)
    c = [sum(p[k] for p in pts) / n for k in range(3)]
    v = 0.0
    for a, b, d in tris:
        A = [pts[a][k] - c[k] for k in range(3)]
        B = [pts[b][k] - c[k] for k in range(3)]
        D = [pts[d][k] - c[k] for k in range(3)]
        v += A[0] * (B[1] * D[2] - B[2] * D[1]) - A[1] * (B[0] * D[2] - B[2] * D[0]) + A[2] * (B[0] * D[1] - B[1] * D[0])
    return v / 6.0


# ---- STL
stl = os.path.join(folder, 'stl', tank + '.stl')
with open(stl, 'rb') as fh:
    data = fh.read()
count = struct.unpack_from('<I', data, 80)[0]
ok_size = len(data) == 84 + 50 * count
pts, tris = [], []
for i in range(count):
    vals = struct.unpack_from('<12f', data, 84 + 50 * i)
    base = len(pts)
    pts.extend([vals[3:6], vals[6:9], vals[9:12]])
    tris.append((base, base + 1, base + 2))
mins = [min(p[k] for p in pts) for k in range(3)]
maxs = [max(p[k] for p in pts) for k in range(3)]
print(f"STL: {count} triangles, file size {'ok' if ok_size else 'WRONG'}, "
      f"size {maxs[0]-mins[0]:.1f} x {maxs[1]-mins[1]:.1f} x {maxs[2]-mins[2]:.1f} mm, "
      f"lowest z {mins[2]:.4f}, signed volume {signed_volume(pts, tris):.0f} mm3")

# ---- 3MF
path = os.path.join(folder, '3mf', tank + '.3mf')
ns = {'m': 'http://schemas.microsoft.com/3dmanufacturing/core/2015/02'}
with zipfile.ZipFile(path) as z:
    names = z.namelist()
    model = ET.fromstring(z.read('3D/3dmodel.model'))
print(f"3MF: package files {sorted(names)}; unit={model.get('unit')}")
boxes = []
problems = 0
for obj in model.findall('m:resources/m:object', ns):
    vs = [(float(v.get('x')), float(v.get('y')), float(v.get('z'))) for v in obj.findall('m:mesh/m:vertices/m:vertex', ns)]
    ts = [(int(t.get('v1')), int(t.get('v2')), int(t.get('v3'))) for t in obj.findall('m:mesh/m:triangles/m:triangle', ns)]
    bad_index = sum(1 for t in ts if max(t) >= len(vs) or min(t) < 0)
    vol = signed_volume(vs, ts)
    lo = [min(p[k] for p in vs) for k in range(3)]
    hi = [max(p[k] for p in vs) for k in range(3)]
    boxes.append((obj.get('name'), lo, hi))
    # Same rule as the writer: the volume only says which way a part faces when it is a real share
    # of the part's box. Open shells (volume near 0) are oriented by the tank's normals instead.
    box = (hi[0] - lo[0]) * (hi[1] - lo[1]) * (hi[2] - lo[2]) or 1.0
    inside_out = vol < 0 and abs(vol) / box >= 0.02
    flag = '' if (bad_index == 0 and not inside_out and abs(lo[2]) < 1e-3) else '   <-- PROBLEM'
    problems += bool(flag)
    print(f"  {obj.get('name'):<34} verts {len(vs):6} tris {len(ts):6} size {hi[0]-lo[0]:6.1f} x {hi[1]-lo[1]:6.1f} x {hi[2]-lo[2]:5.1f} mm"
          f"  volume {vol:9.0f}  z0 {lo[2]:.4f}{flag}")
overlaps = 0
for i in range(len(boxes)):
    for j in range(i + 1, len(boxes)):
        a, b = boxes[i], boxes[j]
        if a[1][0] < b[2][0] and b[1][0] < a[2][0] and a[1][1] < b[2][1] and b[1][1] < a[2][1]:
            overlaps += 1
            print(f"  OVERLAP: {a[0]} / {b[0]}")
bw = max(b[2][0] for b in boxes) - min(b[1][0] for b in boxes)
bd = max(b[2][1] for b in boxes) - min(b[1][1] for b in boxes)
items = len(model.findall('m:build/m:item', ns))
print(f"3MF: {len(boxes)} objects, {items} build items, bed used {bw:.1f} x {bd:.1f} mm, overlaps {overlaps}, problems {problems}")

# ---- OBJ vs FBX (needs Blender)
try:
    import bpy
except ImportError:
    sys.exit(0)


def load(op, **kw):
    bpy.ops.wm.read_factory_settings(use_empty=True)
    op(**kw)
    objs = [o for o in bpy.data.objects if o.type == 'MESH']
    tri = sum(sum(len(p.vertices) - 2 for p in o.data.polygons) for o in objs)
    mats = sorted({s.material.name.split('.')[0] for o in objs for s in o.material_slots if s.material})
    imgs = sorted({i.filepath for i in bpy.data.images if i.filepath})
    return len(objs), tri, mats, imgs


o = load(bpy.ops.wm.obj_import, filepath=os.path.join(folder, 'obj', tank + '.obj'))
f = load(bpy.ops.import_scene.fbx, filepath=os.path.join(folder, 'blender', tank + '.fbx'))
print(f"OBJ: {o[0]} objects, {o[1]} triangles, {len(o[3])} textures linked | FBX: {f[0]} objects, {f[1]} triangles, {len(f[3])} textures")
missing = [p for p in o[3] if not os.path.isfile(bpy.path.abspath(p))]
print(f"OBJ textures missing on disk: {len(missing)}")
