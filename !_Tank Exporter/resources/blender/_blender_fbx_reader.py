"""
Tank Exporter: read an FBX through Blender and emit exactly what fbx_reader.dll returns.

    blender --background --factory-startup --python _blender_fbx_reader.py -- \
        --input <model.fbx> --output <meshes.json>

Mirrors fbx_reader.cpp (build_mesh / scene extraction) so the VB import code can consume
either source unchanged:

  * one record per polygon-vertex (face corner), then a bit-exact dedup (same as the DLL's
    memcmp on its PV struct)
  * the Aspose.3D export inversions the DLL applies:
        normal.x = -nx            (then -0.0 canonicalised to +0.0 on all three components)
        uv0.v    = 1.0f - Y
        uv1.v2   = -Y
        colour channel 0 -> bone indices, channel 1 -> bone weights, byte = round(c * 255)
  * positions / normals / UVs are raw file values (no axis conversion, no unit scale)
  * matrix = column-major TRS from the node's Lcl Translation / Rotation / Scaling
  * diffuse / normal texture = the image feeding the material's base colour / normal map
  * primitive_table / primitive_index custom properties when present ("" / -1 otherwise)

Output JSON:
  {"meshes": [{"name", "primitive_table", "primitive_index", "diffuse", "normal",
               "has_uv2", "color_ch", "matrix": [16],
               "verts": [18 per vertex: x y z nx ny nz u v u2 v2 i1 i2 i3 i4 w1 w2 w3 w4],
               "faces": [3 per triangle]}]}
"""

import os
import re
import sys
import json
import math
import struct
import argparse


def _f32(x):
    return struct.unpack('<f', struct.pack('<f', float(x)))[0]


def _canon(x):
    # -0.0f -> +0.0f, as the DLL does for normals
    return 0.0 if x == 0.0 else x


def _byte(c):
    # C round() is half away from zero; values are >= 0 here
    v = int(math.floor(float(c) * 255.0 + 0.5))
    return 0 if v < 0 else (255 if v > 255 else v)


def _linear_to_srgb(c):
    c = float(c)
    if c <= 0.0:
        return 0.0
    return c * 12.92 if c <= 0.0031308 else 1.055 * (c ** (1.0 / 2.4)) - 0.055


def _parse_argv():
    argv = sys.argv[sys.argv.index('--') + 1:] if '--' in sys.argv else []
    p = argparse.ArgumentParser()
    p.add_argument('--input', required=True)
    p.add_argument('--output', required=True)
    # Import Primitives FBX wants the full node transform (pre/post rotation and pivots included),
    # as the FBX SDK's global transform gave it. The tank import keeps the DLL's plain Lcl TRS.
    p.add_argument('--prepost', action='store_true')
    return p.parse_args(argv)


def _import_fbx(bpy, path, global_scale, prepost=False):
    # Blender multiplies global_scale by UnitScaleFactor / 100. See _pick_scale for the value passed.
    kw = dict(filepath=path,
              use_custom_normals=True,
              use_image_search=False,
              use_manual_orientation=True, axis_forward='Y', axis_up='Z',   # identity: raw file axes
              global_scale=global_scale, apply_unit_scale=False, bake_space_transform=False,
              use_prepost_rot=prepost,
              use_anim=False,
              use_custom_props=True,
              colors_type='SRGB')
    # Drop options this Blender build does not know, one at a time.
    for _ in range(len(kw)):
        try:
            bpy.ops.import_scene.fbx(**kw)
            return
        except TypeError as exc:
            msg = str(exc)
            bad = next((k for k in list(kw) if k != 'filepath' and k in msg), None)
            if bad is None:
                raise
            print(f"[fbx-reader] option not supported, dropped: {bad}")
            kw.pop(bad)
    bpy.ops.import_scene.fbx(filepath=path)


def _image_path(img):
    if img is None:
        return ""
    import bpy
    p = img.filepath_raw or img.filepath or ""
    if not p:
        return ""
    return os.path.normpath(bpy.path.abspath(p))


def _textures(obj):
    from bpy_extras import node_shader_utils
    diffuse = normal = ""
    for slot in obj.material_slots:
        mat = slot.material
        if mat is None or not mat.use_nodes:
            continue
        w = node_shader_utils.PrincipledBSDFWrapper(mat, is_readonly=True)
        try:
            if not diffuse and w.base_color_texture is not None:
                diffuse = _image_path(w.base_color_texture.image)
        except Exception:
            pass
        try:
            if not normal and w.normalmap_texture is not None:
                normal = _image_path(w.normalmap_texture.image)
        except Exception:
            pass
        if diffuse and normal:
            break
    return diffuse, normal


def _corner_color(attr, li, vi):
    d = attr.data[li] if attr.domain == 'CORNER' else attr.data[vi]
    if hasattr(d, 'color_srgb'):
        c = d.color_srgb
        return (c[0], c[1], c[2], c[3])
    c = d.color
    return (_linear_to_srgb(c[0]), _linear_to_srgb(c[1]), _linear_to_srgb(c[2]), c[3])


def _model_name(o):
    raw = o.props[1]
    if isinstance(raw, bytes):
        raw = raw.split(b'\x00\x01')[0].decode('utf-8', 'replace')
    else:
        raw = str(raw).split('\x00\x01')[0]
    if raw.startswith('Model::'):
        raw = raw[len('Model::'):]
    return raw


def _parse(path):
    try:
        from io_scene_fbx import parse_fbx
        return parse_fbx.parse(path)
    except Exception as exc:
        print(f"[fbx-reader] could not parse the file directly ({exc}); using Blender's data only")
        return None, 0


_ADD = {b'Z'[0]: 'add_int8', b'Y'[0]: 'add_int16', b'B'[0]: 'add_bool', b'C'[0]: 'add_char',
        b'I'[0]: 'add_int32', b'F'[0]: 'add_float32', b'D'[0]: 'add_float64', b'L'[0]: 'add_int64',
        b'R'[0]: 'add_bytes', b'S'[0]: 'add_string',
        b'f'[0]: 'add_float32_array', b'd'[0]: 'add_float64_array', b'i'[0]: 'add_int32_array',
        b'l'[0]: 'add_int64_array', b'b'[0]: 'add_bool_array', b'c'[0]: 'add_byte_array'}


def _short_name_copy(path, root, version):
    """Blender cuts object names at 63 bytes and adds a hash, which loses the '~' slot numbers of
    long part names (2018-2019 exports: 'vehicles\\...\\lod0\\Chassis.primitives_processed~11~1').
    When the file has such names, write a temporary copy with short placeholder names, and with
    texture paths made absolute so they still resolve from the temp folder.
    Returns (path to import, {placeholder: real name})."""
    if root is None:
        return path, {}
    names = _fbx_model_names(root)
    if not any(len(n.encode('utf-8')) > 63 for n in names):
        return path, {}
    import tempfile
    from io_scene_fbx import encode_bin
    base = os.path.dirname(os.path.abspath(path))
    mapping = {}

    def conv(e):
        out = encode_bin.FBXElem(e.id)
        props = list(e.props)
        if e.id == b'Model' and len(props) >= 3 and props[2] == b'Mesh':
            real = _model_name(e)
            short = f"TEpart{len(mapping):05d}"
            mapping[short] = real
            props[1] = short.encode('utf-8') + b'\x00\x01Model'
        elif e.id == b'RelativeFilename' and props and isinstance(props[0], bytes) and props[0]:
            rel = props[0].decode('utf-8', 'replace')
            props[0] = os.path.normpath(os.path.join(base, rel)).encode('utf-8')
        for t, v in zip(e.props_type, props):
            getattr(out, _ADD[t])(v)
        for c in e.elems:
            out.elems.append(conv(c))
        return out

    top = encode_bin.FBXElem(b'')
    for e in root.elems:
        top.elems.append(conv(e))
    tmp = os.path.join(tempfile.gettempdir(), "tank_blender_import_names.fbx")
    encode_bin.write(tmp, top, version)
    print(f"[fbx-reader] {sum(len(n.encode('utf-8')) > 63 for n in names)} part names are longer than "
          f"Blender allows; importing a copy with placeholder names")
    return tmp, mapping


def _unit_scale(root):
    if root is not None:
        for el in root.elems:
            if el.id == b'GlobalSettings':
                for c in el.elems:
                    if c.id == b'Properties70':
                        for p in c.elems:
                            if p.props and p.props[0] == b'UnitScaleFactor':
                                v = float(p.props[-1])
                                if v > 0:
                                    return v
    return 100.0


def _creator(root):
    # The application that wrote the file, e.g. "Blender (stable FBX IO) - 4.2.1 LTS - 5.12.4".
    def walk(el):
        for c in el.elems:
            if c.id == b'Creator' and c.props:
                v = c.props[0]
                return v.decode('utf-8', 'replace') if isinstance(v, bytes) else str(v)
            found = walk(c)
            if found:
                return found
        return ''
    return walk(root) if root is not None else ''


def _scene_extent(bpy):
    # Largest side of the box around every mesh, in scene units (metres).
    from mathutils import Vector
    lo = [float('inf')] * 3
    hi = [float('-inf')] * 3
    for o in bpy.data.objects:
        if o.type != 'MESH':
            continue
        for corner in o.bound_box:
            w = o.matrix_world @ Vector(corner)
            for k in range(3):
                lo[k] = min(lo[k], w[k])
                hi[k] = max(hi[k], w[k])
    return max(hi[k] - lo[k] for k in range(3)) if hi[0] >= lo[0] else 0.0


def _import_at_right_scale(bpy, path, root, prepost):
    # Tank Exporter works in the file's raw numbers (metres in its own exports), like the old FBX SDK
    # importer. Blender's importer multiplies by UnitScaleFactor / 100, so raw = global_scale 100 / usf.
    # That is right for Tank Exporter, Aspose and FBX SDK files (the old SDK exporter stored usf 1 with
    # metre values). A file saved by Blender is honest about its units instead: with Blender's default
    # export settings (not the FBX Units Scale ones in the help) it stores usf 1 and puts the x100 on
    # every object, so raw numbers come in 100 times too big. For Blender files, Blender's own units
    # (global_scale 1) are used, unless that makes the model tiny (an old SDK file that went through
    # Blender without being rescaled), in which case the raw numbers are.
    usf = _unit_scale(root)
    raw = 100.0 / usf
    from_blender = 'blender' in _creator(root).lower()
    if not from_blender or abs(raw - 1.0) < 1e-6:
        _import_fbx(bpy, path, raw, prepost)
        return
    _import_fbx(bpy, path, 1.0, prepost)
    size = _scene_extent(bpy)
    if size < 0.3 and 0.3 <= size * raw <= 500.0:
        print(f"[fbx-reader] Blender file is {size:.3f} m in Blender units; using its raw numbers (x{raw:g})")
        bpy.ops.wm.read_factory_settings(use_empty=True)
        _import_fbx(bpy, path, raw, prepost)
    else:
        print(f"[fbx-reader] Blender file with unit scale {usf:g}: using Blender's units ({size:.2f} m)")


def _fbx_model_names(root):
    """Mesh Model names exactly as stored in the FBX, in file order.

    Blender object names are capped at 63 bytes and get '.001' suffixes on collisions, while the
    names the import code relies on (game paths with '~' slot numbers) can be longer or genuinely
    end in '.001' (Blender-written files). Read the real names with Blender's own FBX parser.
    """
    names = []
    if root is None:
        return names
    for el in root.elems:
        if el.id != b'Objects':
            continue
        for o in el.elems:
            if o.id == b'Model' and len(o.props) >= 3 and o.props[2] == b'Mesh':
                names.append(_model_name(o))
    return names


def _raw_normals(root):
    """Per model name: (polygons as control-point tuples, start corner of each polygon, corner normals).

    Normals come straight from the file's first normal layer, the way fbx_reader.dll reads them.
    Blender drops custom normals on faces it considers zero-area (old track meshes are like that),
    so its own normals cannot be trusted for those files.
    """
    out = {}
    if root is None:
        return out
    objs = {}
    for el in root.elems:
        if el.id == b'Objects':
            for o in el.elems:
                if o.props:
                    objs[o.props[0]] = o
    geo_model = {}
    for el in root.elems:
        if el.id == b'Connections':
            for c in el.elems:
                if len(c.props) >= 3:
                    ch, pa = objs.get(c.props[1]), objs.get(c.props[2])
                    if ch is not None and pa is not None and ch.id == b'Geometry' and pa.id == b'Model':
                        geo_model[c.props[1]] = _model_name(pa)
    for gid, name in geo_model.items():
        try:
            g = objs[gid]
            parts = {c.id: c for c in g.elems}
            pvi = list(parts[b'PolygonVertexIndex'].props[0])
            layer = next((c for c in g.elems if c.id == b'LayerElementNormal'), None)
            if layer is None:
                continue
            sub = {c.id: c for c in layer.elems}
            data = list(sub[b'Normals'].props[0])
            mapping = sub[b'MappingInformationType'].props[0] if b'MappingInformationType' in sub else b'ByPolygonVertex'
            ref = sub[b'ReferenceInformationType'].props[0] if b'ReferenceInformationType' in sub else b'Direct'
            index = None
            for key in (b'NormalsIndex', b'NormalIndex'):
                if key in sub:
                    index = list(sub[key].props[0])
            polys, starts, normals = [], [], []
            poly, k, pi = [], 0, 0
            for raw in pvi:
                last = raw < 0
                cp = ~raw if last else raw
                if mapping in (b'ByPolygonVertex',):
                    j = k
                elif mapping in (b'ByVertice', b'ByVertex', b'ByControlPoint'):
                    j = cp
                elif mapping == b'ByPolygon':
                    j = pi
                else:                                   # AllSame
                    j = 0
                if ref == b'IndexToDirect' and index is not None:
                    j = index[j]
                normals.append(tuple(data[j * 3:j * 3 + 3]))
                poly.append(cp)
                k += 1
                if last:
                    starts.append(k - len(poly))
                    polys.append(tuple(poly))
                    poly = []
                    pi += 1
            out[name] = (polys, starts, normals)
        except Exception as exc:
            print(f"[fbx-reader] raw normals unavailable for {name}: {exc}")
    return out


def _align_normals(me, raw):
    """Normal for each Blender corner, taken from the file. Blender keeps the file's polygon and corner
    order but may drop invalid polygons, so walk both lists together. None if they do not line up."""
    if raw is None:
        return None
    polys, starts, normals = raw
    out = [None] * len(me.loops)
    loop_vert = [0] * len(me.loops)
    me.loops.foreach_get('vertex_index', loop_vert)
    rp = 0
    for p in me.polygons:
        lis = list(p.loop_indices)
        vs = tuple(loop_vert[li] for li in lis)
        while rp < len(polys) and polys[rp] != vs:
            rp += 1
        if rp >= len(polys):
            return None
        s = starts[rp]
        for j, li in enumerate(lis):
            out[li] = normals[s + j]
        rp += 1
    return out


def _match_name(obj_name, remaining):
    """Pick the FBX name this Blender object came from (and remove it from 'remaining')."""
    if obj_name in remaining:                       # untouched by Blender
        remaining.remove(obj_name)
        return obj_name
    base = re.sub(r'\.\d{3}$', '', obj_name)       # Blender collision suffix
    for cand in remaining:                         # exact after removing the suffix
        if cand == base:
            remaining.remove(cand)
            return cand
    for cand in remaining:                         # truncated to 63 bytes by Blender
        if len(base) >= 32 and cand.startswith(base):
            remaining.remove(cand)
            return cand
    return obj_name


def _extract(obj, fbx_names, raw_normals, placeholders):
    me = obj.data
    if obj.name in placeholders:
        name = placeholders[obj.name]
    else:
        name = _match_name(obj.name, fbx_names) if fbx_names else obj.name
    file_normals = _align_normals(me, raw_normals.get(name))
    if raw_normals.get(name) is not None and file_normals is None:
        print(f"[fbx-reader] {name}: polygons do not line up with the file; using Blender's normals")
    # Files written by _blender_runner.py keep the full part name in 'te_name', because Blender caps
    # object names at 63 bytes. Use it only when this name is exactly that cut-down form, so an object
    # the user duplicated or renamed in Blender keeps its own name.
    te_name = obj.get('te_name')
    if isinstance(te_name, str) and te_name != name and \
            name == te_name.encode('utf-8')[:63].decode('utf-8', 'ignore'):
        name = te_name

    use_corner = hasattr(me, 'corner_normals')
    if not use_corner:
        try:
            me.calc_normals_split()
        except AttributeError:
            pass

    uv0 = me.uv_layers[0].data if len(me.uv_layers) >= 1 else None
    uv1 = me.uv_layers[1].data if len(me.uv_layers) >= 2 else None
    cols = [a for a in me.color_attributes]
    col0 = cols[0] if len(cols) >= 1 else None
    col1 = cols[1] if len(cols) >= 2 else None

    cache = {}
    verts = []
    faces = []

    def corner(li):
        vi = me.loops[li].vertex_index
        co = me.vertices[vi].co
        if file_normals is not None:
            n = file_normals[li]
        else:
            v3 = me.corner_normals[li].vector if use_corner else me.loops[li].normal
            n = (v3.x, v3.y, v3.z)
        x, y, z = _f32(co.x), _f32(co.y), _f32(co.z)
        nx, ny, nz = _canon(_f32(-n[0])), _canon(_f32(n[1])), _canon(_f32(n[2]))
        u = v = u2 = v2 = 0.0
        if uv0 is not None:
            uv = uv0[li].uv
            u = _f32(uv.x)
            v = _f32(1.0 - _f32(uv.y))
        if uv1 is not None:
            uv = uv1[li].uv
            u2 = _f32(uv.x)
            v2 = -_f32(uv.y)
        bi = (0, 0, 0, 0)
        bw = (0, 0, 0, 0)
        if col0 is not None:
            bi = tuple(_byte(c) for c in _corner_color(col0, li, vi))
        if col1 is not None:
            bw = tuple(_byte(c) for c in _corner_color(col1, li, vi))
        rec = (x, y, z, nx, ny, nz, u, v, u2, v2) + bi + bw
        key = struct.pack('<10f8B', *rec)
        idx = cache.get(key)
        if idx is None:
            idx = len(verts) // 18
            cache[key] = idx
            verts.extend(rec)
        return idx

    for poly in me.polygons:
        loops = list(poly.loop_indices)
        ids = [corner(li) for li in loops]
        for k in range(1, len(ids) - 1):          # triangles stay as-is; larger faces are fanned
            faces.extend((ids[0], ids[k], ids[k + 1]))

    mb = obj.matrix_basis
    matrix = [float(mb[r][c]) for c in range(4) for r in range(4)]   # column-major

    diffuse, normal = _textures(obj)
    table = obj.get('primitive_table', '')
    index = obj.get('primitive_index', -1)
    loop_vert = [0] * len(me.loops)
    me.loops.foreach_get('vertex_index', loop_vert)
    return {
        'name': name,
        'parent': obj.parent.name if obj.parent is not None else '',
        'cp_count': (max(loop_vert) + 1) if loop_vert else 0,   # highest control point used + 1
        'primitive_table': str(table) if table is not None else '',
        'primitive_index': int(index) if index is not None else -1,
        'diffuse': diffuse,
        'normal': normal,
        'has_uv2': 1 if uv1 is not None else 0,
        'color_ch': len(cols),
        'matrix': matrix,
        'verts': verts,
        'faces': faces,
    }


def main():
    args = _parse_argv()
    import bpy
    bpy.ops.wm.read_factory_settings(use_empty=True)
    root, version = _parse(args.input)
    import_path, placeholders = _short_name_copy(args.input, root, version)
    _import_at_right_scale(bpy, import_path, root, args.prepost)
    if import_path != args.input:
        try:
            os.remove(import_path)
        except OSError:
            pass
    fbx_names = _fbx_model_names(root)
    raw_normals = _raw_normals(root)
    root = None
    meshes = []
    # Exact-name matches first, so a suffixed or truncated object cannot take another mesh's name.
    objs = [o for o in bpy.data.objects
            if o.type == 'MESH' and o.data is not None and len(o.data.vertices) > 0]
    objs.sort(key=lambda o: (o.name not in fbx_names and o.name not in placeholders, o.name))
    # Output in the file's order, as fbx_reader.dll and the FBX SDK read them. Taken before extraction,
    # because _match_name removes each name from fbx_names as it is matched.
    order = {}
    for i, n in enumerate(fbx_names):
        order.setdefault(n, i)
    for obj in objs:
        meshes.append(_extract(obj, fbx_names, raw_normals, placeholders))
    meshes.sort(key=lambda m: order.get(m['name'], len(order)))
    with open(args.output, 'w', encoding='utf-8') as fh:
        json.dump({'meshes': meshes}, fh)
    print(f"[fbx-reader] wrote {args.output} with {len(meshes)} meshes")


if __name__ == '__main__':
    main()
