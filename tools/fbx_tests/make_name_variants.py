"""Write copies of a Tank Exporter FBX with its part names in each historical format.

Run with Blender (it supplies io_scene_fbx):
    blender --background --factory-startup --python make_name_variants.py -- <source.fbx> <out_dir>

The source must use the current names (american\\A38_T92\\normal\\l\\Hull.pri~11~5). Every variant
also has the primitive_table / primitive_index / te_name tags removed, as happens when a file goes
through Blender or 3ds Max without custom properties, so the import has to go by the name alone:

  v2018.fbx      vehicles\\american\\A38_T92\\normal\\lod0\\Hull.primitives_processed~11~5
  v2019a.fbx     american\\A38_T92\\normal\\lod0\\Hull.primitives_processed~11~5
  v2019b.fbx     american\\A38_T92\\normal\\lod0\\Hull.primitives~11~5
  vcurrent.fbx   american\\A38_T92\\normal\\l\\Hull.pri~11~5        (tags removed only)
  vslash.fbx     american/A38_T92/normal/l/Hull.pri~11~5
"""
import os
import re
import sys
from io_scene_fbx import parse_fbx, encode_bin

ADD = {
    b'Z'[0]: 'add_int8', b'Y'[0]: 'add_int16', b'B'[0]: 'add_bool', b'C'[0]: 'add_char',
    b'I'[0]: 'add_int32', b'F'[0]: 'add_float32', b'D'[0]: 'add_float64', b'L'[0]: 'add_int64',
    b'R'[0]: 'add_bytes', b'S'[0]: 'add_string',
    b'f'[0]: 'add_float32_array', b'd'[0]: 'add_float64_array', b'i'[0]: 'add_int32_array',
    b'l'[0]: 'add_int64_array', b'b'[0]: 'add_bool_array', b'c'[0]: 'add_byte_array',
}
TAGS = {b'primitive_table', b'primitive_index', b'te_name'}


def convert(e, rename, drop_tags):
    out = encode_bin.FBXElem(e.id)
    props = list(e.props)
    if e.id == b'Model' and len(props) >= 3 and props[2] == b'Mesh':
        name, _, cls = props[1].partition(b'\x00\x01')
        props[1] = rename(name.decode('utf-8')).encode('utf-8') + b'\x00\x01' + cls
    for t, v in zip(e.props_type, props):
        getattr(out, ADD[t])(v)
    for c in e.elems:
        if drop_tags and c.id == b'P' and c.props and c.props[0] in TAGS:
            continue
        out.elems.append(convert(c, rename, drop_tags))
    return out


def write_variant(root, ver, path, rename, drop_tags=True):
    top = encode_bin.FBXElem(b'')
    for e in root.elems:
        top.elems.append(convert(e, rename, drop_tags))
    encode_bin.write(path, top, ver)
    print("wrote", path)


def v2018(n):
    n = n.replace('\\l\\', '\\lod0\\').replace('.pri~', '.primitives_processed~')
    return 'vehicles\\' + n


def main():
    src, out_dir = sys.argv[sys.argv.index('--') + 1:][:2]
    os.makedirs(out_dir, exist_ok=True)
    root, ver = parse_fbx.parse(src)
    write_variant(root, ver, os.path.join(out_dir, 'v2018.fbx'), v2018)
    write_variant(root, ver, os.path.join(out_dir, 'v2019a.fbx'),
                  lambda n: n.replace('\\l\\', '\\lod0\\').replace('.pri~', '.primitives_processed~'))
    write_variant(root, ver, os.path.join(out_dir, 'v2019b.fbx'),
                  lambda n: n.replace('\\l\\', '\\lod0\\').replace('.pri~', '.primitives~'))
    write_variant(root, ver, os.path.join(out_dir, 'vcurrent.fbx'), lambda n: n)
    write_variant(root, ver, os.path.join(out_dir, 'vslash.fbx'), lambda n: n.replace('\\', '/'))


if __name__ == '__main__':
    main()
