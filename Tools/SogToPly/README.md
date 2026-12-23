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

## Optional fixed colors from a viewpoint

Without `--sh-camera`, output keeps the original DC colors. When higher-order spherical harmonics (SH) are present, the converter validates their palette and labels and warns that it will omit those bands.

For a scene viewed mostly from one spot, you can evaluate the SH color of every splat from that spot once on the PC. Supply the perspective camera **position** in native SOG coordinates, in the same units as the centers. For VR, choose the midpoint between the eyes. A camera target or forward vector will give incorrect colors.

~~~powershell
.\.venv\Scripts\python.exe sog_to_ply.py "D:\Scans\Room.sog" "D:\Scans\Room-view.ply" --sh-camera -1 -2 -3
~~~

The example corresponds to a PlayCanvas camera at `(1, 2, -3)` when the only scene transform is the usual 180° rotation about Z. Convert that camera with `(x, y, z) → (-x, -y, z)`. If your scene has other transforms, apply the inverse of the complete file-to-world transform to the camera position instead. For Unity this must also undo any handedness conversion, scaling, rotation and translation applied during preparation or placement.

The resulting PLY contains ordinary DC fields and a comment recording the camera. It needs no runtime SH evaluation. Colors stay fixed as the viewer moves. Rotation around a fixed perspective eye leaves each splat's SH color unchanged, while translation changes the viewing rays, particularly for nearby surfaces. Retain the source SOG for other viewpoints. The option fails if `shN` is missing, malformed, or a splat center coincides with the camera and has no defined viewing direction.

The implementation evaluates bands 1 through 3 along the normalized ray from eye to center in the file frame. It adds the terms in gamma-encoded RGB, applies the zero floor after the sum and preserves values above 1 in the PLY. Subsequent color quantization and blending in a renderer can affect the result. See the [SOG v2 coordinate and palette definitions](https://developer.playcanvas.com/user-manual/gaussian-splatting/formats/sog-v2/) and the [shared SH basis in §3.5.1](https://developer.playcanvas.com/user-manual/gaussian-splatting/formats/sog/).

## Scope and Python API

- Input can be a flat `.sog` ZIP with `meta.json` at its root, a directory containing `meta.json`, or a local JSON manifest. All referenced lossless WebP layers must be alongside the manifest. ZIP members must be stored or deflated. Encrypted archives, paths in layer names, animated images, SOG v1/v3 and streamed LoD indexes are unsupported.
- The [PlayCanvas SOG v2 specification](https://developer.playcanvas.com/user-manual/gaussian-splatting/formats/sog-v2/) defines the input layout. The tool rejects `2dgs` and warns on `antialiased` because that training mode is lost on export and coverage may change.
- Both modes write binary little-endian PLY with 14 float32 attributes per splat. It stores XYZ, three DC coefficients, logit opacity, three logarithmic scales and a WXYZ quaternion. Exact alpha 0 and 1 map to negative and positive infinity in the logit field.
- Allow 56 MB of disk per million splats, plus the header. The decoder holds five unpacked data textures in RAM and processes 65,536 vertices per batch. `--max-splats` defaults to 9,400,000 vertices. The separate `--max-texels` limit defaults to 16,777,216 pixels per image, including padding. Raising these memory guards does not change Unity or headset limits. The JSON manifest is limited to 1 MiB and the PLY header to 64 KiB.
- With a camera, the decoder also retains one 16-bit palette index per splat and at most 2.82 MiB of packed RGB coefficient indices. It expands one coefficient per batch at a time. Decoding the WebP layers requires additional temporary memory.

~~~python
from sog_to_ply import convert

count = convert("Room.sog", "Room.ply", max_splats=4_000_000, max_texels=4096**2,
                credits=["Scan by Example Author"])
count = convert("Room.sog", "Room-view.ply", sh_camera=(-1., -2., -3.))
~~~

`convert` returns the vertex count. It raises a validation or file error on failure. On non-Windows systems the target filesystem must support hard links. Run the synthetic tests with `.\.venv\Scripts\python.exe -B -m unittest -v test_sog_to_ply.py`. A verified Windows configuration was Python 3.12.9, NumPy 1.26.4, Pillow 10.2.0 and libwebp 1.3.2.

## Credits and licenses

The first two lines of an optional UTF-8 `ATTRIBUTION.txt` alongside the manifest become PLY comments. Use repeated `--credit` options for extra lines. Comments use ASCII escapes for non-ASCII text. Keep complete source credits, license terms and a record of changes with any published derivative. Conversion grants no additional rights to a scene.

This tool implements the conversion independently. The [PlayCanvas SplatTransform reader](https://github.com/playcanvas/splat-transform/blob/v3.13.1/src/lib/readers/read-sog.ts) and [color convention](https://github.com/playcanvas/splat-transform/blob/v3.13.1/src/lib/gpu/gaussian-input.ts) are [MIT-licensed references](https://github.com/playcanvas/splat-transform/blob/v3.13.1/LICENSE). No PlayCanvas software, scans or dependency binaries are bundled. NumPy uses BSD-3-Clause. The tested Pillow 10.2.0 distribution uses HPND. For redistribution, consult the licenses shipped with the actual installed packages, including bundled codecs.
