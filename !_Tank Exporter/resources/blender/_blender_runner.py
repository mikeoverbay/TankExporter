"""
Tank Exporter: write an FBX through Blender's own FBX exporter.

    blender --background --factory-startup --python _blender_runner.py -- \
        --input <payload.json> --output <model.fbx>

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
    # Drop options this Blender build does not know, one at a time.
    for _ in range(len(kw)):
        try:
            return bpy.ops.export_scene.fbx(**kw)
        except TypeError as exc:
            msg = str(exc)
            bad = next((k for k in list(kw) if k != 'filepath' and k in msg), None)
            if bad is None:
                raise
            print(f"[fbx-writer] option not supported, dropped: {bad}")
            kw.pop(bad)
    return bpy.ops.export_scene.fbx(filepath=path)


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

    result = _export(bpy, args.output)
    if 'FINISHED' not in result or not os.path.isfile(args.output):
        print(f"[fbx-writer] export failed: {result}")
        sys.exit(4)
    print(f"[fbx-writer] wrote {args.output} with {count} meshes")


if __name__ == '__main__':
    main()
