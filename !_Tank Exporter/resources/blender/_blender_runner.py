"""
Tank Exporter: write the loaded tank as FBX, OBJ, STL or 3MF through Blender.

    blender --background --factory-startup --python _blender_runner.py -- \
        --input <payload.json> --output <file> [--format fbx|obj|stl|3mf] [--scale N] [--bed MM]

  fbx  Blender's FBX exporter (below). The default.
  obj  Blender's OBJ exporter, same Y-up orientation as the FBX, with materials and textures.
  stl  The whole tank assembled, for 3D printing: binary STL in millimetres at 1:N (--scale,
       default 35), Z up, standing on Z = 0.
  3mf  Every part as its own object, laid out in rows on the print bed (--bed row width in mm,
       default 200), each standing on Z = 0, in millimetres at 1:N. Parts are named after the tank
       part (Hull, Turret_01, Chassis track_L ...).
For STL and 3MF each part's triangles are turned to face outward (game meshes are not closed, and
the tank transforms include mirroring), so slicers see solid parts. Nothing is repaired or closed.

The payload is written by modBlenderBridge.write_export_payload. It carries the data the old
Aspose export (mod_Exporter.export_aspose_fbx) put in the file, already converted the same way:

  * control points   = the tank's vertex positions, unchanged
  * normals          = (-nx, ny, nz), with nz also negated on track meshes
  * UV0              = (u, 1 - v), UV1 = (u2, -v2)
  * colour 0 / 1     = (r, g, b, a) / (ir, ig, ib, ia): bone indices and weights
  * loc / quat / scale = the node transform (Aspose's decomposition of the component matrix)
  * primitive_table / primitive_index custom properties, and the part name with its game path

The file is a standard Y-up FBX (the same axis settings Aspose wrote), so 3ds Max, Maya and
Blender open it the same way as the old exports. Vertex data is written as-is; only the object
transforms are pre-rotated so that Blender's Z-up -> Y-up conversion lands on the tank's values.
_blender_fbx_reader.py reads these files back.

Output: <model.fbx> next to the texture folder named in the payload (tex_dir). Texture paths are
written relative to the FBX.
"""

import os
import sys
import json
import argparse

FBX_FORWARD = '-Z'
FBX_UP = 'Y'


def _parse_argv():
    argv = sys.argv[sys.argv.index('--') + 1:] if '--' in sys.argv else []
    p = argparse.ArgumentParser()
    p.add_argument('--input', required=True)
    p.add_argument('--output', required=True)
    p.add_argument('--format', default='fbx', choices=('fbx', 'obj', 'stl', '3mf'))
    p.add_argument('--scale', type=float, default=35.0, help='print scale 1:N (stl, 3mf)')
    p.add_argument('--bed', type=float, default=200.0, help='3mf layout row width in mm')
    return p.parse_args(argv)


def _image(bpy, tex_dir, file_name, images, non_color):
    """Image datablock for a texture in tex_dir. A missing file still gets linked by name,
    the same as the old export, so the reference survives if the file is added later."""
    if not file_name:
        return None
    key = (file_name.lower(), non_color)
    if key in images:
        return images[key]
    path = os.path.join(tex_dir, file_name)
    img = None
    if os.path.isfile(path):
        try:
            img = bpy.data.images.load(path, check_existing=False)
        except Exception as exc:
            print(f"[fbx-writer] could not load {path}: {exc}")
    if img is None:
        print(f"[fbx-writer] texture not found, linking by name only: {path}")
        img = bpy.data.images.new(file_name, 1, 1)
        img.source = 'FILE'
        img.filepath = path
    if non_color:
        try:
            img.colorspace_settings.name = 'Non-Color'
        except Exception:
            pass
    images[key] = img
    return img


def _material(bpy, m, tex_dir, images):
    mat = bpy.data.materials.new(m.get('material') or 'TankMat')
    mat.use_nodes = True
    nodes = mat.node_tree.nodes
    links = mat.node_tree.links
    bsdf = nodes.get('Principled BSDF') or nodes.new('ShaderNodeBsdfPrincipled')

    am = _image(bpy, tex_dir, m.get('diffuse'), images, False)
    if am is not None:
        tex = nodes.new('ShaderNodeTexImage')
        tex.image = am
        tex.location = (-400, 250)
        links.new(tex.outputs['Color'], bsdf.inputs['Base Color'])

    nm = _image(bpy, tex_dir, m.get('normal'), images, True)
    if nm is not None:
        tex = nodes.new('ShaderNodeTexImage')
        tex.image = nm
        tex.location = (-600, -150)
        nmap = nodes.new('ShaderNodeNormalMap')
        nmap.location = (-250, -150)
        links.new(tex.outputs['Color'], nmap.inputs['Color'])
        links.new(nmap.outputs['Normal'], bsdf.inputs['Normal'])
    return mat


def _per_corner(values, width, loop_verts):
    """Expand per-vertex data (flat list, `width` floats each) to one entry per face corner."""
    out = []
    for vi in loop_verts:
        b = vi * width
        out.extend(values[b:b + width])
    return out


def _build(bpy, m, tex_dir, images, to_blender):
    from mathutils import Matrix, Quaternion, Vector

    name = m['name']
    pos = m['positions']
    nv = len(pos) // 3
    idx = m['indices']
    verts = [(pos[i * 3], pos[i * 3 + 1], pos[i * 3 + 2]) for i in range(nv)]
    faces = [(idx[i], idx[i + 1], idx[i + 2]) for i in range(0, len(idx) - 2, 3)]

    me = bpy.data.meshes.new(name)
    me.from_pydata(verts, [], faces)
    # Drops degenerate and duplicate triangles. Blender's FBX importer drops them on the way
    # back in anyway, so the imported result is the same either way.
    me.validate(clean_customdata=False)
    me.update(calc_edges=True)

    loop_verts = [0] * len(me.loops)
    me.loops.foreach_get('vertex_index', loop_verts)

    uv = m.get('uv')
    if uv:
        layer = me.uv_layers.new(name='UVMap')
        layer.data.foreach_set('uv', _per_corner(uv, 2, loop_verts))
    uv2 = m.get('uv2')
    if uv2:
        layer = me.uv_layers.new(name='UVMap2')
        layer.data.foreach_set('uv', _per_corner(uv2, 2, loop_verts))

    # Bone indices / weights: written linear, so the file holds exactly these values.
    for attr_name, key in (('Color', 'color0'), ('Color2', 'color1')):
        data = m.get(key)
        if data:
            attr = me.color_attributes.new(name=attr_name, type='FLOAT_COLOR', domain='POINT')
            attr.data.foreach_set('color', data[:len(attr.data) * 4])

    nrm = m.get('normals')
    if nrm:
        try:
            me.shade_smooth()
        except AttributeError:
            me.polygons.foreach_set('use_smooth', [True] * len(me.polygons))
        if hasattr(me, 'use_auto_smooth'):
            me.use_auto_smooth = True
        me.normals_split_custom_set_from_vertices(
            [(nrm[i * 3], nrm[i * 3 + 1], nrm[i * 3 + 2]) for i in range(nv)])

    me.materials.append(_material(bpy, m, tex_dir, images))

    obj = bpy.data.objects.new(name, me)
    bpy.context.scene.collection.objects.link(obj)
    if obj.name != name:
        print(f"[fbx-writer] Blender shortened the name {name!r} to {obj.name!r}; "
              f"the full name is kept in the te_name property")
    obj['te_name'] = name
    if m.get('primitive_table'):
        obj['primitive_table'] = m['primitive_table']
    obj['primitive_index'] = int(m.get('primitive_index', -1))

    loc, quat, scale = m['loc'], m['quat'], m['scale']
    target = Matrix.LocRotScale(Vector(loc), Quaternion(quat), Vector(scale))
    obj.matrix_basis = to_blender @ target
    return obj


def _export(bpy, path):
    kw = dict(filepath=path,
              use_selection=False,
              object_types={'MESH'},
              global_scale=1.0,
              apply_unit_scale=True,
              apply_scale_options='FBX_SCALE_UNITS',   # data unscaled, UnitScaleFactor 100 (as Aspose wrote)
              axis_forward=FBX_FORWARD, axis_up=FBX_UP,
              bake_space_transform=False,
              use_mesh_modifiers=False,
              mesh_smooth_type='FACE',
              use_triangles=False,
              use_tspace=False,
              colors_type='LINEAR',
              prioritize_active_color=False,
              use_custom_props=True,
              add_leaf_bones=False,
              bake_anim=False,
              path_mode='RELATIVE',
              embed_textures=False)
    return _call(bpy.ops.export_scene.fbx, kw)


def _call(op, kw):
    """Run a Blender operator, dropping options this Blender build does not know, one at a time."""
    for _ in range(len(kw)):
        try:
            return op(**kw)
        except TypeError as exc:
            bad = next((k for k in list(kw) if k != 'filepath' and k in str(exc)), None)
            if bad is None:
                raise
            print(f"[fbx-writer] option not supported, dropped: {bad}")
            kw.pop(bad)
    return op(filepath=kw['filepath'])


def _export_obj(bpy, path):
    # Same orientation as the FBX (Y up, -Z forward), so the OBJ lines up with FBX exports.
    return _call(bpy.ops.wm.obj_export, dict(
        filepath=path, export_selected_objects=False, apply_modifiers=False,
        forward_axis='NEGATIVE_Z', up_axis='Y', global_scale=1.0,
        export_uv=True, export_normals=True, export_colors=False,
        export_materials=True, path_mode='RELATIVE',
        export_triangulated_mesh=False, export_object_groups=False))


# ---- 3D printing (STL / 3MF) -------------------------------------------------------------

def _sub(a, b):
    return (a[0] - b[0], a[1] - b[1], a[2] - b[2])


def _cross(a, b):
    return (a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0])


def _dot(a, b):
    return a[0] * b[0] + a[1] * b[1] + a[2] * b[2]


def _part_label(obj):
    """'american\\A38_T92\\normal\\l\\Chassis.pri~11~3' + table 'track_L_Shape.indices'
    -> 'Chassis track_L_Shape'."""
    name = str(obj.get('te_name') or obj.name).replace('/', '\\').split('\\')[-1]
    base = name.split('.')[0].split('~')[0] or name
    table = str(obj.get('primitive_table') or '').replace('.indices', '')
    if table in ('', 'indices'):
        return base
    return f"{base} {table}"


def _print_parts(bpy, mm_per_unit):
    """Every mesh as welded triangles in millimetres, in Blender's Z-up world space, with the
    triangles of each part turned to face outward (positive signed volume)."""
    parts = []
    for obj in sorted(bpy.data.objects, key=lambda o: o.name):
        if obj.type != 'MESH' or not obj.data.polygons:
            continue
        mw = obj.matrix_world
        me = obj.data
        pts, index, remap = [], {}, []
        for v in me.vertices:
            w = mw @ v.co
            p = (w.x * mm_per_unit, w.y * mm_per_unit, w.z * mm_per_unit)
            key = (round(p[0], 4), round(p[1], 4), round(p[2], 4))     # weld coincident vertices
            i = index.get(key)
            if i is None:
                i = len(pts)
                index[key] = i
                pts.append(p)
            remap.append(i)
        # The tank's own normals, in the same world space, decide which way the faces point: a triangle
        # "agrees" when its winding faces the same side as the normals at its corners.
        nmat = mw.to_3x3().inverted_safe().transposed()
        has_cn = hasattr(me, 'corner_normals')
        tris, vote = [], 0
        for poly in me.polygons:
            vs = [remap[i] for i in poly.vertices]
            lis = list(poly.loop_indices)
            for k in range(1, len(vs) - 1):
                t = (vs[0], vs[k], vs[k + 1])
                if len(set(t)) != 3:
                    continue
                tris.append(t)
                g = _cross(_sub(pts[t[1]], pts[t[0]]), _sub(pts[t[2]], pts[t[0]]))
                corner = [lis[0], lis[k], lis[k + 1]]
                ns = [me.corner_normals[li].vector if has_cn else me.loops[li].normal for li in corner]
                avg = nmat @ (ns[0] + ns[1] + ns[2])
                d = _dot(g, (avg.x, avg.y, avg.z))
                vote += 1 if d > 0 else (-1 if d < 0 else 0)
        if not tris:
            continue
        n = len(pts)
        c = (sum(p[0] for p in pts) / n, sum(p[1] for p in pts) / n, sum(p[2] for p in pts) / n)
        vol = 0.0
        for a, b, d in tris:
            vol += _dot(_sub(pts[a], c), _cross(_sub(pts[b], c), _sub(pts[d], c)))
        # The signed volume decides when it is a real share of the part's bounding box (closed or nearly
        # closed parts: hull, chassis, tracks, gun). Open shells (some turrets) have almost no volume, so
        # there the tank's normals decide. (Normals are not used first: on parts whose node transform
        # carries the extra Y/Z flip of the FBX convention they point against the geometry.)
        box = 1.0
        for k in range(3):
            box *= max(p[k] for p in pts) - min(p[k] for p in pts)
        share = abs(vol) / 6.0 / box if box > 0 else 0.0
        if share >= 0.02:
            flip, why = vol < 0, f"volume ({share:.0%} of its box)"
        elif abs(vote) >= 0.2 * len(tris):
            flip, why = vote < 0, f"normals {vote:+d}/{len(tris)} (volume only {share:.2%} of its box)"
        else:
            flip, why = vol < 0, f"volume ({share:.2%} of its box, normals mixed {vote:+d}/{len(tris)})"
        print(f"[fbx-writer] {_part_label(obj)}: faces {'flipped' if flip else 'kept'}, decided by {why}")
        if flip:
            tris = [(a, d, b) for a, b, d in tris]
        parts.append({'name': _part_label(obj), 'pts': pts, 'tris': tris})
    if not parts:
        raise RuntimeError("nothing to export")
    return parts


def _write_stl(path, parts):
    """Binary STL of the assembled tank, standing on Z = 0."""
    import struct
    zmin = min(p[2] for part in parts for p in part['pts'])
    total = sum(len(part['tris']) for part in parts)
    with open(path, 'wb') as fh:
        fh.write(b'Tank Exporter STL (mm)'.ljust(80, b' '))
        fh.write(struct.pack('<I', total))
        for part in parts:
            pts = part['pts']
            for a, b, d in part['tris']:
                A, B, D = pts[a], pts[b], pts[d]
                n = _cross(_sub(B, A), _sub(D, A))
                ln = (n[0] ** 2 + n[1] ** 2 + n[2] ** 2) ** 0.5 or 1.0
                fh.write(struct.pack('<12fH', n[0] / ln, n[1] / ln, n[2] / ln,
                                     A[0], A[1], A[2] - zmin, B[0], B[1], B[2] - zmin,
                                     D[0], D[1], D[2] - zmin, 0))
    print(f"[fbx-writer] STL: {len(parts)} parts, {total} triangles")


def _write_3mf(path, parts, bed, title, scale):
    """3MF with every part as its own object, laid out in rows on the bed, each on Z = 0."""
    import zipfile
    from xml.sax.saxutils import escape, quoteattr
    gap = 5.0
    boxes = []
    for part in parts:
        xs = [p[0] for p in part['pts']]
        ys = [p[1] for p in part['pts']]
        zs = [p[2] for p in part['pts']]
        boxes.append((min(xs), min(ys), min(zs), max(xs), max(ys), max(zs)))
    # Deepest parts first; fill a row left to right, start a new row when it would pass the bed width.
    order = sorted(range(len(parts)), key=lambda i: -(boxes[i][4] - boxes[i][1]))
    x = y = row_depth = 0.0
    offset = {}
    for i in order:
        bx = boxes[i]
        w, d = bx[3] - bx[0], bx[4] - bx[1]
        if x > 0 and x + w > bed:
            x, y, row_depth = 0.0, y + row_depth + gap, 0.0
        offset[i] = (x - bx[0], y - bx[1], -bx[2])
        x += w + gap
        row_depth = max(row_depth, d)
    used_w = max(offset[i][0] + boxes[i][3] for i in offset)
    used_d = max(offset[i][1] + boxes[i][4] for i in offset)

    out = ['<?xml version="1.0" encoding="UTF-8"?>',
           '<model unit="millimeter" xml:lang="en-US" '
           'xmlns="http://schemas.microsoft.com/3dmanufacturing/core/2015/02">',
           f'<metadata name="Title">{escape(title)}</metadata>',
           '<metadata name="Application">Tank Exporter</metadata>',
           f'<metadata name="Description">{escape(f"{title} at 1:{scale:g}, {len(parts)} parts")}</metadata>',
           '<resources>']
    for i, part in enumerate(parts):
        ox, oy, oz = offset[i]
        out.append(f'<object id="{i + 1}" type="model" name={quoteattr(part["name"])}><mesh><vertices>')
        out.extend(f'<vertex x="{p[0] + ox:.4f}" y="{p[1] + oy:.4f}" z="{p[2] + oz:.4f}"/>' for p in part['pts'])
        out.append('</vertices><triangles>')
        out.extend(f'<triangle v1="{a}" v2="{b}" v3="{d}"/>' for a, b, d in part['tris'])
        out.append('</triangles></mesh></object>')
    out.append('</resources><build>')
    out.extend(f'<item objectid="{i + 1}"/>' for i in range(len(parts)))
    out.append('</build></model>')

    types = ('<?xml version="1.0" encoding="UTF-8"?>'
             '<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">'
             '<Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>'
             '<Default Extension="model" ContentType="application/vnd.ms-package.3dmanufacturing-3dmodel+xml"/>'
             '</Types>')
    rels = ('<?xml version="1.0" encoding="UTF-8"?>'
            '<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">'
            '<Relationship Target="/3D/3dmodel.model" Id="rel0" '
            'Type="http://schemas.microsoft.com/3dmanufacturing/2013/01/3dmodel"/>'
            '</Relationships>')
    with zipfile.ZipFile(path, 'w', zipfile.ZIP_DEFLATED) as z:
        z.writestr('[Content_Types].xml', types)
        z.writestr('_rels/.rels', rels)
        z.writestr('3D/3dmodel.model', '\n'.join(out))
    print(f"[fbx-writer] 3MF: {len(parts)} parts laid out on {used_w:.1f} x {used_d:.1f} mm")


def main():
    args = _parse_argv()
    import bpy
    from bpy_extras.io_utils import axis_conversion

    with open(args.input, 'r', encoding='utf-8') as fh:
        payload = json.load(fh)

    bpy.ops.wm.read_factory_settings(use_empty=True)
    tex_dir = payload.get('tex_dir') or os.path.dirname(args.output)

    # The exporter turns Blender's Z-up space into the file's Y-up space with this matrix and
    # applies it to each object's transform. Pre-apply the inverse so the file gets the tank's
    # own transform.
    to_file = axis_conversion(to_forward=FBX_FORWARD, to_up=FBX_UP).to_4x4()
    to_blender = to_file.inverted()

    images = {}
    count = 0
    for m in payload.get('meshes', []):
        _build(bpy, m, tex_dir, images, to_blender)
        count += 1

    if args.format == 'fbx':
        result = _export(bpy, args.output)
    elif args.format == 'obj':
        result = _export_obj(bpy, args.output)
    else:
        parts = _print_parts(bpy, 1000.0 / max(args.scale, 0.001))
        if args.format == 'stl':
            _write_stl(args.output, parts)
        else:
            _write_3mf(args.output, parts, args.bed, payload.get('name') or 'Tank', args.scale)
        result = {'FINISHED'}
    if 'FINISHED' not in result or not os.path.isfile(args.output):
        print(f"[fbx-writer] export failed: {result}")
        sys.exit(4)
    print(f"[fbx-writer] wrote {args.output} ({args.format}) with {count} meshes")


if __name__ == '__main__':
    main()
