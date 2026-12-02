# FBX import tests

Automated checks for the FBX import, so nobody has to load files by hand.

## 1. Compare the two readers (seconds, no window)

The Debug build has a test switch that reads an FBX, writes everything it got to a text file, and exits
before the main window opens:

```
"!_Tank Exporter.exe" --dump-fbx <model.fbx> <out.txt> dll|blender
```

`dll` uses fbx_reader.dll, `blender` uses Blender 4.2 (`resources\blender\_blender_fbx_reader.py`).
Compare the two dumps with Blender's bundled Python:

```
"C:\Program Files\Blender Foundation\Blender 4.2\4.2\python\bin\python.exe" compare_corners.py dll.txt blender.txt
"C:\Program Files\Blender Foundation\Blender 4.2\4.2\python\bin\python.exe" compare_dumps.py   dll.txt blender.txt
```

`compare_corners.py` matches triangles by position and compares every corner's UVs, UV2, bone bytes and
normals. A good result is `uv mismatches=0 uv2 mismatches=0 bone mismatches=0 | normals >1deg off=0`
for every part. `compare_dumps.py` compares names, tags, texture paths, matrices and counts.

## 2. Full GUI import

`gui_import_test.ps1 -Exe <path to exe> -Fbx <model.fbx>` starts the app with `--import-fbx`, waits for
the import, prints the texture log (one `color_Id` per part; 0 means the texture failed to load),
screenshots the window and closes only the instance it started.

## 3. Export: Blender against the old Aspose export

`export_test.ps1 -Exe <path to exe> -Tank A38_T92` starts the app with `--export-test <tank> <folder>`.
It loads the tank from the game files (taking the default Components choice), writes it with the old
Aspose exporter (`aspose\<tank>.fbx`) and with Blender (`blender\<tank>.fbx`), and closes only the
instance it started. Dump both with `--dump-fbx ... blender` and compare as in section 1: names, tags,
matrices, counts and faces should be the same, with UV / UV2 / bone mismatches 0 and normals within a
fraction of a degree (Blender stores custom normals slightly rounded).

## 4. Old part-name formats

`make_name_variants.py` (run with Blender, see its header) writes copies of a current export with the
part names of each era (2018 `vehicles\...\lod0\...primitives_processed~`, 2019, current, `/`
separators) and without the tags; `make_dup_variant.py` duplicates the hull the way a user does in
Blender. Import each with `gui_import_test.ps1`: it lists the window the import ends on. "Extract?"
(or the loaded tank) means the parts matched the tank; "Opps!" means a name was not recognised.

## 5. Import Primitives FBX (Blender against the old FBX SDK reader)

`"!_Tank Exporter.exe" --dump-primitives <model.fbx> <out.txt> sdk|blender` runs only the reading step of
File > Import Primitives FBX and writes every group (header, matrix, every corner with packed normal,
colour bytes and tangents). Compare with `compare_primitives.py sdk.txt blender.txt`. Known, expected
differences: colour bytes on files that store colours per vertex and UV2 on files that index their UV
layers (the SDK code read both from the wrong elements), and the duplicate triangles Blender drops.
`gui_import_test.ps1 -Switch --import-primitives-fbx -Fbx <file>` runs the real menu command
(add `--primitives-sdk` to the arguments to run it with the old reader instead).

All the switches here (`--dump-fbx`, `--import-fbx`, `--export-test`, `--dump-primitives`,
`--import-primitives-fbx`, `--primitives-sdk`) are temporary test hooks and must come out before a release.

All three switches (`--dump-fbx`, `--import-fbx`, `--export-test`) are temporary test hooks (see the
release-blocker list) and must come out before a release.
