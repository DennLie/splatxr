# SOG v2 to Gaussian PLY or compact Unity sources

Convert a local PlayCanvas SOG v2 scene on a PC, then select the resulting `.ply` in Unity's **SplatXR > Prepare Quest Scenes**. The tool preserves the source coordinates and original splat order. Choose the scene orientation during preparation. It never uploads a scan or fetches URLs.

For a smaller single-file input to the same editor window, see [Compact Unity sources](#compact-unity-sources-experimental).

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

The destination folder must exist. The tool refuses to overwrite a file, even if it appears during conversion. It stages each output beside the target, then publishes the finished PLY last. Exit code 0 means success, 1 indicates a conversion error, and 2 indicates incorrect command-line arguments.

## Compact Unity sources (experimental)

Use the same Python environment as above. The source can be a SOG v2 archive, a folder or a JSON manifest. Choose a new output filename in an existing folder.

~~~powershell
python tenbyte.py scene.sog scene.tbsh --max-bytes 20000000
python tenbyte.py scan/meta.json scan.tb29 --credit "Scan by Example Author"
~~~

| Output | Source data | In Unity |
|---|---|---|
| `.tbsh` | Requires `shN` of degree 1, 2 or 3. Stores one 8-bit index per original and 256 half-precision SH3 vectors. Missing higher terms are zero. | Select the file in **SplatXR > Prepare Quest Scenes**. Enable **Directional Colors** for the usual `.sxrq` and `.sxrh` pair. |
| `.tb29` | Stores base color only. The encoder warns when it discards higher bands. | Select the file in the same window to prepare a static-color `.sxrq`. |

Keep the compact input on the PC. The byte limit covers that input file, including metadata, tables and any directional palette. The headset still loads the [usual baked files](../../SplatXRToolkit/README.md#quest-directional-colors-experimental), which can be considerably larger. The default budget is ten bytes per original with a minimum budget of 256 KiB. If the scene cannot fit, increase `--max-bytes`. A failed conversion publishes no new file. Existing targets are never overwritten.

The encoder preserves every source row, SOG position code, position bound and omitted rotation axis. It uses spatial differences, scene-specific scalar quantization and interleaved range ANS. Base color, opacity, scale and orientation can change. A larger palette is reduced using usage-weighted clustering. Keep the source and compare multiple viewpoints before shipping.

Both v1 formats accept 1 to 9,400,000 originals, a maximum 128 MiB compact file and 16 KiB of compact metadata. Input archives are limited to 512 MiB and each texture to 4096² texels. Signed-log coordinates must fit [-40, 40], log scales [-40, 20], DC coefficients [-1000, 1000] and directional coefficients [-127, 127]. Conversion and editor preparation use additional working memory. The editor checks lengths, CRC-32, tables, values and entropy termination before emitting rows. CRC-32 detects accidental corruption. Use trusted sources.

The compact metadata includes the full optional UTF-8 `ATTRIBUTION.txt`, repeated `--credit` lines and a SHA-256 digest of the manifest. Retain the credits and license terms separately with published derivatives. In Python, `tenbyte.convert(source, destination, max_bytes=20000000)` returns the original count. For in-memory use, `tenbyte.encode(source, directional=True, max_bytes=20000000)` returns the count and complete file bytes. Run both test suites with `python -B -m unittest test_sog_to_ply test_tenbyte`.

## Optional directional colors for Unity preparation

For a SOG v2 scene with higher-order spherical harmonics (`shN`), keep the original DC colors in the PLY and export the directional terms separately.

~~~powershell
python sog_to_ply.py scene.sog scene.ply --sh-sidecar
~~~

1. Keep `scene.ply` and `scene.sogsh` together with the same filename stem. The converter reserves neither filename and refuses to replace either output. It stages both files first, publishes the sidecar, then publishes the PLY. If publication of the PLY fails, it attempts to roll back its own sidecar. A crash can leave a sidecar without its parent.
2. Select **only the PLY** in **SplatXR > Prepare Quest Scenes** and enable **Directional Colors**. The editor checks both files, then feeds the source-order coefficients into the same baker as embedded `f_rest_*` properties. The baker handles the scene transform, palette quantization and spatial order. Editing the PLY, including credit comments, requires a new export of the pair.
3. Use the resulting `.sxrq` and `.sxrh` with the [scene library](../../SplatXRToolkit/README.md#quest-directional-colors-experimental). The `.sogsh` file stays on the preparation machine.

With **Directional Colors** disabled, the editor reads the base colors without opening a sidecar. With it enabled, a declared but missing, corrupted or mismatched file fails preparation. An unmarked PLY never opens a neighboring `.sogsh`. Existing PLY files with embedded coefficients retain their original import path. Older importers that ignore the PLY declaration will see only the DC colors.

The option accepts SH degrees 1, 2 and 3. It requires finite coefficients in the baker's interval [-127, 127] and a palette of 1 to 65,536 entries. The sidecar uses `64 + 180 × palette entries + 2 × original splats` bytes. For two million splats and a full palette this is 15,796,544 bytes. A separate 45-float row per splat would occupy 360,000,000 bytes. During conversion the sidecar mode holds the 16-bit labels, packed coefficient indices and up to 11.25 MiB of float32 palette data. The editor validates one bounded payload before passing rows to the baker.

### SOGSH v1 file layout

All numbers are little endian. There is no alignment padding or trailer. The PLY gets one `obj_info SplatXR-SOGSH 1 <digest>` line after its format line. Its vertex rows match the default conversion byte for byte.

| Byte offset | Encoding | Meaning |
|---:|---|---|
| 0 | 8 ASCII bytes | `SXRSOGSH` |
| 8 | uint32 | Version 1 |
| 12 | uint32 | Original vertex count `n` |
| 16 | uint32 | Palette entry count `k` |
| 20 | uint32 | Original SH degree `d` |
| 24 | uint64 | Complete PLY size in bytes |
| 32 | 32 bytes | SHA-256 of the entire PLY including the declaration |
| 64 | float32[k,3,15] | Row-major palette in source slot order. Within each slot, R then G then B, each with 15 coefficients in increasing degree and order. The first `(d+1)²−1` terms are present. All remaining terms are zero. |
| 64 + 180k | uint16[n] | One original SOG palette index per PLY vertex, in file order. Each must be less than `k`. |

The declaration contains the 64 lowercase hexadecimal digits of SHA-256 over `sidecar[0:24]` followed by `sidecar[64:]`. Excluding the PLY length and digest avoids a circular dependency. Different SH data produces a different PLY declaration even when every DC vertex is identical. These checks detect mixed or damaged files. They do not authenticate the publisher.

## Optional fixed colors from a viewpoint

With neither color option, output keeps the original DC colors. When higher-order spherical harmonics (SH) are present, the converter validates their palette and labels and warns that it will omit those bands. Choose only one of `--sh-camera` and `--sh-sidecar`.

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
- All modes write binary little-endian PLY with 14 float32 attributes per splat. It stores XYZ, three DC coefficients, logit opacity, three logarithmic scales and a WXYZ quaternion. Exact alpha 0 and 1 map to negative and positive infinity in the logit field.
- Allow 56 MB of disk per million splats, plus the header. The decoder holds five unpacked data textures in RAM and processes 65,536 vertices per batch. `--max-splats` defaults to 9,400,000 vertices. The separate `--max-texels` limit defaults to 16,777,216 pixels per image, including padding. Raising these memory guards does not change Unity or headset limits. The JSON manifest is limited to 1 MiB and the PLY header to 64 KiB.
- With a camera, the decoder also retains one 16-bit palette index per splat and at most 2.82 MiB of packed RGB coefficient indices. It expands one coefficient per batch at a time. Decoding the WebP layers requires additional temporary memory.

~~~python
from sog_to_ply import convert

count = convert("Room.sog", "Room.ply", max_splats=4_000_000, max_texels=4096**2,
                credits=["Scan by Example Author"])
count = convert("Room.sog", "Room-view.ply", sh_camera=(-1., -2., -3.))
count = convert("scene.sog", "scene.ply", sh_sidecar=True)
~~~

`convert` returns the vertex count. It raises a validation or file error on failure. On non-Windows systems the target filesystem must support hard links. Run the synthetic tests with `.\.venv\Scripts\python.exe -B -m unittest -v test_sog_to_ply.py`. A verified Windows configuration was Python 3.12.9, NumPy 1.26.4, Pillow 10.2.0 and libwebp 1.3.2.

## Credits and licenses

The first two lines of an optional UTF-8 `ATTRIBUTION.txt` alongside the manifest become PLY comments. Use repeated `--credit` options for extra lines. Comments use ASCII escapes for non-ASCII text. Keep complete source credits, license terms and a record of changes with any published derivative. Conversion grants no additional rights to a scene.

This tool implements the conversion independently. The [PlayCanvas SplatTransform reader](https://github.com/playcanvas/splat-transform/blob/v3.13.1/src/lib/readers/read-sog.ts) and [color convention](https://github.com/playcanvas/splat-transform/blob/v3.13.1/src/lib/gpu/gaussian-input.ts) are [MIT-licensed references](https://github.com/playcanvas/splat-transform/blob/v3.13.1/LICENSE). No PlayCanvas software, scans or dependency binaries are bundled. NumPy uses BSD-3-Clause. The tested Pillow 10.2.0 distribution uses HPND. For redistribution, consult the licenses shipped with the actual installed packages, including bundled codecs.
