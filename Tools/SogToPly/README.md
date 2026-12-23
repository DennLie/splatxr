# SOG v2 to Gaussian PLY

Convert a local PlayCanvas SOG v2 scene on a PC, then select the resulting `.ply` in Unity's **SplatXR > Prepare Quest Scenes**. The tool preserves the source coordinates and original splat order. Choose the scene orientation during preparation. It never uploads a scan or fetches URLs.

## Windows quick start

Use Python 3.12 with NumPy and a current Pillow build that includes WebP. Run these commands in PowerShell from the script folder to prepare an isolated environment. For offline use, prepare the environment before disconnecting. Conversion itself requires no network.

~~~powershell
py -3.12 -m venv .venv
.\.venv\Scripts\python.exe -m pip install --upgrade numpy pillow
.\.venv\Scripts\python.exe -c "from PIL import features; print(features.version('webp'))"
~~~

Before opening each WebP layer, the converter checks the linked library and stops if its version is unknown or below 1.3.2. The minimum addresses [CVE-2023-4863](https://www.cve.org/CVERecord?id=CVE-2023-4863), described in the [Pillow 10.0.1 security notes](https://pillow.readthedocs.io/en/stable/releasenotes/10.0.1.html). Keep Pillow and its codecs updated. A system-linked Pillow build may also require an update to the system WebP library.

Choose the command that matches your source.

~~~powershell
.\.venv\Scripts\python.exe sog_to_ply.py "D:\Scans\Room.sog" "D:\Scans\Room.ply"
.\.venv\Scripts\python.exe sog_to_ply.py "D:\Scans\Atrium" "D:\Scans\Atrium.ply"
.\.venv\Scripts\python.exe sog_to_ply.py "D:\Scans\Park\meta.json" "D:\Scans\Park.ply" --credit "Scan by Example Author"
~~~

The destination folder must exist. The tool refuses to overwrite a file, even if it appears during conversion. It writes a temporary file beside the target, then publishes the finished PLY. Exit code 0 means success, 1 indicates a conversion error, and 2 indicates incorrect command-line arguments.

## Scope and Python API

- Input can be a flat `.sog` ZIP with `meta.json` at its root, a directory containing `meta.json`, or a local JSON manifest. All referenced lossless WebP layers must be alongside the manifest. ZIP members must be stored or deflated. Encrypted archives, paths in layer names, animated images, SOG v1/v3 and streamed LoD indexes are unsupported.
- The [PlayCanvas SOG v2 specification](https://developer.playcanvas.com/user-manual/gaussian-splatting/formats/sog-v2/) defines the input layout. The tool rejects `2dgs` and warns on `antialiased` because that training mode is lost on export and coverage may change.
- **Color is DC only.** The converter checks the declared SH palette dimensions and all used labels, then warns that view-dependent bands will be omitted. Keep the original SOG. Output is binary little-endian PLY with 14 float32 attributes per splat. It stores XYZ, three DC coefficients, logit opacity, three logarithmic scales and a WXYZ quaternion. Exact alpha 0 and 1 map to negative and positive infinity in the logit field.
- Allow 56 MB of disk per million splats, plus the header. The decoder holds five unpacked data textures in RAM and processes 65,536 vertices per batch. `--max-splats` defaults to 9,400,000 vertices. The separate `--max-texels` limit defaults to 16,777,216 pixels per image, including padding. Raising these memory guards does not change Unity or headset limits. The JSON manifest is limited to 1 MiB and the PLY header to 64 KiB.

~~~python
from sog_to_ply import convert

count = convert("Room.sog", "Room.ply", max_splats=4_000_000, max_texels=4096**2,
                credits=["Scan by Example Author"])
~~~

`convert` returns the vertex count. It raises a validation or file error on failure. On non-Windows systems the target filesystem must support hard links. Run the synthetic tests with `.\.venv\Scripts\python.exe -B -m unittest -v test_sog_to_ply.py`. A verified Windows configuration was Python 3.12.9, NumPy 1.26.4, Pillow 10.2.0 and libwebp 1.3.2.

## Credits and licenses

The first two lines of an optional UTF-8 `ATTRIBUTION.txt` alongside the manifest become PLY comments. Use repeated `--credit` options for extra lines. Comments use ASCII escapes for non-ASCII text. Keep complete source credits, license terms and a record of changes with any published derivative. Conversion grants no additional rights to a scene.

This tool implements the conversion locally. No PlayCanvas software, scans or dependency binaries are bundled. NumPy uses BSD-3-Clause. The tested Pillow 10.2.0 distribution uses HPND. For redistribution, consult the licenses shipped with the actual installed packages, including bundled codecs.
