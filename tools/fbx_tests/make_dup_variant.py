"""Write a copy of a Blender-written Tank Exporter FBX with the hull duplicated, the way a user adds
a part in Blender (Shift+D): the copy keeps the hull's custom properties, primitive_index included.

    blender --background --factory-startup --python make_dup_variant.py -- <source.fbx> <out.fbx>

The import must keep the original hull in its slot and add the copy as a new part.
"""
import sys
import bpy

src, out = sys.argv[sys.argv.index('--') + 1:][:2]
bpy.ops.wm.read_factory_settings(use_empty=True)
axes = dict(axis_forward='-Z', axis_up='Y')   # same in and out, so transforms round-trip
bpy.ops.import_scene.fbx(filepath=src, use_custom_props=True, use_manual_orientation=True, **axes)
hull = next(o for o in bpy.data.objects if o.type == 'MESH' and 'Hull' in o.name)
copy = hull.copy()
copy.data = hull.data.copy()
copy.name = hull.name + '.001'          # what Blender names a duplicate
copy.location.x += 3.0
bpy.context.scene.collection.objects.link(copy)
print("duplicated", hull.name, "->", copy.name, "tags:", dict(copy.items()))
bpy.ops.export_scene.fbx(filepath=out, use_custom_props=True, object_types={'MESH'},
                         apply_scale_options='FBX_SCALE_UNITS', bake_anim=False,
                         path_mode='RELATIVE', **axes)
print("wrote", out)
