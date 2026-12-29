"""Offline SOG v2 to uncompressed Gaussian PLY for SplatXR Quest Scene Prepare."""
import argparse
from contextlib import contextmanager
import hashlib
import io
import json
import math
import ntpath
import os
from pathlib import Path, PureWindowsPath
import re
import stat
import struct
import sys
import tempfile
from typing import NamedTuple, Optional
import warnings
from zipfile import BadZipFile, ZipFile, ZIP_DEFLATED, ZIP_STORED
from zlib import error as ZlibError

import numpy as np
from PIL import Image, features


DEFAULT_MAX_SPLATS = 9_400_000
DEFAULT_MAX_TEXELS = 4096 * 4096
PROPERTIES = ("x y z f_dc_0 f_dc_1 f_dc_2 opacity scale_0 scale_1 scale_2 "
              "rot_0 rot_1 rot_2 rot_3").split()


def require(ok, message):
    if not ok:
        raise ValueError(message)


def reserved(name):
    if hasattr(ntpath, "isreserved"):
        return ntpath.isreserved(name)
    return PureWindowsPath(name).is_reserved()


def basename(name):
    if (not isinstance(name, str) or not name or name.endswith((".", " ")) or
            any(ord(c) < 32 or c in '/\\:*?"<>|' for c in name) or
            reserved(name)):
        raise ValueError(f"Expected a local filename, got {name!r}")
    return name


@contextmanager
def source_files(source):
    """Access named local files only. Do not extract an archive or follow a layer symlink."""
    path = Path(source)
    if path.is_dir():
        path /= "meta.json"
    if path.suffix.lower() == ".json":
        def read(name, limit, optional=False):
            file = path.parent / basename(name)
            if optional and not os.path.lexists(file):
                return None
            require(not file.is_symlink() and file.is_file() and
                    file.resolve().parent == path.parent.resolve(), f"Missing or unsafe file: {name}")
            require(file.stat().st_size <= limit, f"File exceeds size limit: {name}")
            with file.open("rb") as stream:
                data = stream.read(limit + 1)
            require(len(data) <= limit, f"File exceeds size limit: {name}")
            return data

        yield read, path.name
        return

    require(path.suffix.lower() == ".sog", "Expected a .sog archive, directory or JSON manifest.")
    with ZipFile(path) as archive:
        names = set()
        for info in archive.infolist():
            name = basename(info.orig_filename)
            require(info.filename == name and name.casefold() not in names, f"Ambiguous ZIP entry: {name!r}")
            names.add(name.casefold())
            mode = stat.S_IFMT(info.external_attr >> 16)
            require(mode in (0, stat.S_IFREG) and not info.flag_bits & 1 and
                    info.compress_type in (ZIP_STORED, ZIP_DEFLATED), f"Unsupported ZIP entry: {name}")

        def read(name, limit, optional=False):
            try:
                info = archive.getinfo(basename(name))
            except KeyError:
                if optional:
                    return None
                raise ValueError(f"Missing ZIP entry: {name}") from None
            require(info.file_size <= limit, f"ZIP entry exceeds size limit: {name}")
            with archive.open(info) as stream:
                data = stream.read(limit + 1)
            require(len(data) == info.file_size, f"Truncated ZIP entry: {name}")
            return data

        yield read, "meta.json"


def unique_keys(items):
    result = {}
    for key, value in items:
        require(key not in result, f"Duplicate manifest key: {key}")
        result[key] = value
    return result


def numbers(obj, field, size, dtype):
    items = obj.get(field)
    require(isinstance(items, list) and len(items) == size and
            all(type(item) in (float, int) for item in items), f"Expected {size} numbers in {field}.")
    with np.errstate(over="ignore"):
        vals = np.asarray(items, dtype=dtype)
    require(np.isfinite(vals).all(), f"Non-finite or out-of-range value in {field}.")
    return vals


def check_webp():
    # Pillow can link to a system library, so check the actual decoder, not Pillow's version.
    try:
        version = features.version("webp")
    except (AttributeError, ImportError, ValueError, RuntimeError):
        version = None
    valid = isinstance(version, str) and re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+", version)
    require(valid and tuple(map(int, version.split("."))) >= (1, 3, 2),
            f"Need libwebp 1.3.2 or newer. Detected {version!r}. Upgrade Pillow and check its WebP support.")


def texture(read, name, channels, count, max_texels, *, shape=None, width=None):
    check_webp()
    # Texture padding varies by exporter. Cap decoded image size independently of splat count.
    raw = read(name, 8 * max_texels + (1 << 20))
    require(raw[:4] == b"RIFF" and raw[8:12] == b"WEBP" and
            int.from_bytes(raw[4:8], "little") + 8 == len(raw), f"Invalid WebP container: {name}")
    # Lossy or animated WebP cannot reliably preserve the packed integers.
    pos, image_size = 12, None
    while pos < len(raw):
        tag = raw[pos:pos + 4]
        size = int.from_bytes(raw[pos + 4:pos + 8], "little")
        require(size > 0 and pos + 8 + size <= len(raw) and tag not in (b"VP8 ", b"ANIM", b"ANMF"),
                f"Expected lossless, static WebP: {name}")
        if tag == b"VP8L":
            require(image_size is None and size >= 5 and raw[pos + 8] == 47, f"Invalid VP8L layer: {name}")
            wh = int.from_bytes(raw[pos + 9:pos + 13], "little")
            image_size = (1 + (wh & 16383), 1 + ((wh >> 14) & 16383))
        pos += 8 + size + size % 2
    require(pos == len(raw) and image_size and count <= image_size[0] * image_size[1] and
            (shape is None or shape == image_size) and (width is None or width == image_size[0]),
            f"Invalid or inconsistent image dimensions: {name}")
    require(image_size[0] * image_size[1] <= max_texels, f"{name} exceeds {max_texels} texels.")
    with Image.open(io.BytesIO(raw), formats=["WEBP"]) as img:
        require(img.size == image_size and not getattr(img, "is_animated", False), f"Invalid texture: {name}")
        pixels = np.asarray(img.convert("RGBA" if channels == 4 else "RGB"))
    return pixels.reshape(-1, channels)[:count], image_size


def camera_position(value):
    if value is None:
        return None
    message = "Expected three finite SOG coordinates for --sh-camera X Y Z."
    require(isinstance(value, (list, tuple, np.ndarray)) and np.ndim(value) == 1 and len(value) == 3 and
            all(isinstance(v, (int, float, np.integer, np.floating)) and not isinstance(v, bool) for v in value),
            message)
    with np.errstate(over="ignore"):
        camera = np.array(value, dtype="f8")
    require(np.isfinite(camera).all(), message)
    return camera


def dc_basis(unit, count):
    """Yield real SH basis values divided by Y00, ordered by degree then m."""
    x, y, z = unit.T
    yield -math.sqrt(3) * y
    yield math.sqrt(3) * z
    yield -math.sqrt(3) * x
    if count == 3:
        return
    xy = x*y
    xx, yy, zz = x*x, y*y, z*z
    yield math.sqrt(15) * xy
    yield -math.sqrt(15) * y*z
    yield math.sqrt(5) / 2 * (3*zz - 1)
    yield -math.sqrt(15) * x*z
    yield math.sqrt(15) / 2 * (xx - yy)
    if count == 8:
        return
    yield -math.sqrt(35/8) * y * (3*xx - yy)
    yield math.sqrt(105) * xy*z
    yield -math.sqrt(21/8) * y * (5*zz - 1)
    yield math.sqrt(7) / 2 * z * (5*zz - 3)
    yield -math.sqrt(21/8) * x * (5*zz - 1)
    yield math.sqrt(105) / 2 * z * (xx - yy)
    yield -math.sqrt(35/8) * x * (xx - 3*yy)


class ShProfile(NamedTuple):
    camera: Optional[np.ndarray]
    codebook: np.ndarray
    centroids: np.ndarray
    labels: np.ndarray

    def bake(self, rows, start):
        # File-space ray from the perspective eye to each gaussian, before any Unity transform.
        ray = rows[:, :3] - self.camera
        scale = np.max(np.abs(ray), axis=1)
        if (scale == 0).any():
            index = start + np.flatnonzero(scale == 0)[0]
            raise ValueError(f"SH camera coincides with splat {index}. Choose a different position.")
        ray /= scale[:, None]
        ray /= np.sqrt(np.sum(ray*ray, axis=1))[:, None]
        # Store the evaluated gamma-space color in the existing DC fields. Fetch
        # one coefficient at a time instead of expanding a per-splat SH tensor.
        dc = rows[:, 3:6].astype("f8")
        labels = self.labels[start:start + len(rows)]
        for j, weight in enumerate(dc_basis(ray, self.centroids.shape[1])):
            dc += weight[:, None] * self.codebook[self.centroids[labels, j]]
        # RGB = 0.5 + Y00 * dc. Apply the zero floor only after summing all bands.
        np.maximum(dc, -math.sqrt(math.pi), out=dc)
        require(np.isfinite(dc).all() and dc.max() <= np.finfo("f4").max,
                f"SH color outside float32 range in batch starting at {start}.")
        rows[:, 3:6] = dc


def layers(meta, read, n, max_texels, sh_camera=None, sh_sidecar=False):
    model = meta.get("model", "default")
    require(model != "2dgs", "Unsupported 2dgs model. This converter expects 3D Gaussian splats.")
    require(model in ("default", "antialiased"), f"Unsupported SOG model: {model!r}.")
    if model == "antialiased":
        warnings.warn("Conversion omits the antialiased training mode. "
                      "Gaussian coverage and brightness may differ.", UserWarning, stacklevel=3)
    names = {}
    seen = set()
    has_sh = meta.get("shN") is not None
    require(sh_camera is None or has_sh, "--sh-camera requires higher-order SH data (shN).")
    require(not sh_sidecar or has_sh, "--sh-sidecar requires higher-order SH data (shN).")
    profile = None
    groups = {"means": 2, "scales": 1, "quats": 1, "sh0": 1}
    if has_sh:
        groups["shN"] = 2
    for key, count in groups.items():
        block = meta.get(key)
        require(isinstance(block, dict), f"Missing or invalid {key} section.")
        files = block.get("files")
        require(isinstance(files, list) and len(files) == count, f"Expected {count} files in {key}.")
        for name in files:
            folded = basename(name).casefold()
            require(folded.endswith(".webp") and folded not in seen, f"Invalid or repeated layer: {name!r}")
            seen.add(folded)
        names[key] = files

    lo = numbers(meta["means"], "mins", 3, "f8")
    hi = numbers(meta["means"], "maxs", 3, "f8")
    require((lo <= hi).all() and np.max(np.abs([lo, hi])) <= np.log(float(np.finfo("f4").max)),
            "Invalid or unrepresentable SOG position bounds.")
    levels = numbers(meta["scales"], "codebook", 256, "<f4")
    palette = numbers(meta["sh0"], "codebook", 256, "<f4")
    with np.errstate(over="ignore", under="ignore"):
        sigma = np.exp(levels.astype("f8")).astype("f4")
    require(np.isfinite(sigma).all() and (sigma > 0).all(), "Scale codebook is outside the float32 range.")

    lower, shape = texture(read, names["means"][0], 3, n, max_texels)
    if has_sh:
        extra = meta["shN"]
        bands, entries = extra.get("bands"), extra.get("count")
        require(type(bands) is int and bands in (1, 2, 3) and type(entries) is int and 0 < entries <= 65536,
                "Invalid higher-order SH description.")
        book = numbers(extra, "codebook", 256, "<f4")
        coeffs = (0, 3, 8, 15)[bands]
        width = 64 * coeffs
        rows = (entries + 63) // 64
        table, _ = texture(read, names["shN"][0], 3, width * rows, max_texels, width=width)
        if sh_camera is not None or sh_sidecar:
            # Copy out the used palette and release any large texture padding.
            centroids = table[:entries * coeffs].reshape(entries, coeffs, 3).copy()
            profile = ShProfile(sh_camera, book, centroids, np.empty(n, dtype="<u2"))
        del table
        labels, _ = texture(read, names["shN"][1], 3, n, max_texels, shape=shape)
        # The first n texels hold little-endian 16-bit labels in red and green.
        # Padding is arbitrary and every possible label fits a full 65536-entry palette.
        if entries < 65536 or profile is not None:
            for start in range(0, n, 65536):
                block = labels[start:start + 65536]
                ids = block[:, 0] | (block[:, 1].astype("u2") << 8)
                if entries < 65536:
                    require((ids < entries).all(), "SH label refers to a missing palette entry.")
                if profile is not None:
                    profile.labels[start:start + len(ids)] = ids
            del block
        del labels
        if profile is None:
            warnings.warn(f"Skipping {bands} higher-order spherical harmonic (SH) bands. "
                          "Output retains DC color only.", UserWarning, stacklevel=3)
    upper, _ = texture(read, names["means"][1], 3, n, max_texels, shape=shape)
    scales, _ = texture(read, names["scales"][0], 3, n, max_texels, shape=shape)
    sh, _ = texture(read, names["sh0"][0], 4, n, max_texels, shape=shape)
    rotations, _ = texture(read, names["quats"][0], 4, n, max_texels, shape=shape)
    return lo, hi, levels, palette, lower, upper, scales, sh, rotations, profile


def quaternion(q, start):
    """Restore WXYZ in PLY order. Alpha 252..255 identifies the missing component."""
    abc = (q[:, :3].astype("f8") / 255. - .5) * np.sqrt(2.)
    mode = q[:, 3].astype("i4") - 252
    magnitude = np.sum(abc**2, axis=1)
    # Some v2 exporters truncate instead of rounding. Allow one full UNORM8 step
    # per component in the largest-component check, including a tie after decoding.
    valid = (mode >= 0) & (mode <= 3) & (magnitude + np.max(abc**2, axis=1) <= 1 + 8 / 255)
    if not valid.all():
        raise ValueError(f"Invalid quaternion at splat {start + np.flatnonzero(~valid)[0]}.")
    result = np.empty((len(q), 4), dtype="<f4")
    mask = mode[:, None] == np.arange(4)[None, :]
    result[mask] = np.sqrt(1. - magnitude)
    result[~mask] = abc.ravel()
    return result


def header(n, credits, sh_camera=None, sh_id=None):
    lines = ["ply", "format binary_little_endian 1.0"]
    if sh_id is not None:
        lines.append(f"obj_info SplatXR-SOGSH 1 {sh_id}")
    for credit in credits:
        require(isinstance(credit, str) and credit.isprintable(), "Credits must be single printable lines.")
        lines.append("comment " + credit.replace("\u2014", "-"))
    colors = "DC colors only"
    if sh_camera is not None:
        colors = "SH baked to DC at SOG camera " + " ".join(format(v, ".17g") for v in sh_camera)
    lines += [f"comment SOG v2 to PLY for SplatXR. Original positions, {colors}.", f"element vertex {n}"]
    lines += ["property float " + name for name in PROPERTIES]
    data = "\n".join(lines + ["end_header", ""]).encode("ascii", "backslashreplace")
    require(len(data) <= 65536, "Credits exceed SplatXR's 64 KiB PLY header limit.")
    return data


def write_rows(output, n, lo, hi, levels, palette, lower, upper, scales, sh, rotations, profile=None):
    for start in range(0, n, 65536):
        sl = slice(start, min(n, start + 65536))
        encoded = (upper[sl].astype("u2") << 8) | lower[sl]
        coord = lo + encoded * (hi - lo) / 65535.
        rows = np.empty((len(coord), len(PROPERTIES)), dtype="<f4")
        rows[:, :3] = np.sign(coord) * np.expm1(np.abs(coord))
        rows[:, 3:6] = palette[sh[sl, :3]]
        if profile is not None and profile.camera is not None:
            profile.bake(rows, start)
        a = sh[sl, 3].astype("f8")
        # Standard PLY uses logits. Byte endpoints 0 and 255 map to signed infinities.
        with np.errstate(divide="ignore"):
            rows[:, 6] = np.log(a) - np.log(255. - a)
        rows[:, 7:10] = levels[scales[sl]]
        rows[:, 10:] = quaternion(rotations[sl], start)
        require(np.isfinite(rows[:, :6]).all() and np.isfinite(rows[:, 7:]).all()
                and not np.isnan(rows[:, 6]).any(), f"Invalid numeric data in batch starting at {start}.")
        rows.tofile(output)


def sidecar_data(profile):
    # Channel-major float32 rows match QuestHarmonicBaker.Add. Pad missing bands with zero.
    entries, width, _ = profile.centroids.shape
    bands = {3: 1, 8: 2, 15: 3}[width]
    palette = np.zeros((entries, 3, 15), dtype="<f4")
    for channel in range(3):
        palette[:, channel, :width] = profile.codebook[profile.centroids[:, :, channel]]
    require(palette.min() >= -127 and palette.max() <= 127, "SH coefficient outside the baker's [-127, 127] range.")
    prefix = struct.pack("<8sIIII", b"SXRSOGSH", 1, len(profile.labels), entries, bands)
    pin = hashlib.sha256(prefix)
    pin.update(palette)
    pin.update(profile.labels)
    return pin.hexdigest(), (prefix, palette, profile.labels)


def write_sidecar(output, ply, parts):
    # The PLY pins the prefix and payload. The remaining 40 bytes bind the complete PLY.
    digest = hashlib.sha256()
    with ply.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1 << 20), b""):
            digest.update(chunk)
    prefix, palette, labels = parts
    output.write(prefix)
    output.write(struct.pack("<Q", ply.stat().st_size))
    output.write(digest.digest())
    output.write(palette)
    output.write(labels)


def publish(temp, target):
    if os.name == "nt":
        os.rename(temp, target)  # On Windows rename fails if the destination exists.
    else:
        os.link(temp, target)


def convert(source, destination, *, max_splats=DEFAULT_MAX_SPLATS, max_texels=DEFAULT_MAX_TEXELS,
            credits=(), sh_camera=None, sh_sidecar=False):
    """Convert one local archive/manifest/directory. Return the number of PLY vertices."""
    target = Path(destination)
    require(target.suffix.lower() == ".ply", "Output filename must end in .ply.")
    basename(target.name)
    if os.path.lexists(target):
        raise FileExistsError(f"Refusing to overwrite {target}")
    require(target.parent.is_dir(), f"Output directory does not exist: {target.parent}")
    require(type(max_splats) is int and 0 < max_splats <= 2147483647, "Invalid splat limit.")
    require(type(max_texels) is int and 0 < max_texels <= 16384**2, "Invalid WebP texel limit.")
    sh_camera = camera_position(sh_camera)
    require(type(sh_sidecar) is bool, "Expected a Boolean for sh_sidecar.")
    require(not sh_sidecar or sh_camera is None, "--sh-camera and --sh-sidecar are mutually exclusive.")
    if sh_sidecar:
        side = target.with_suffix(".sogsh")
        basename(side.name)
        if os.path.lexists(side):
            raise FileExistsError(f"Refusing to overwrite {side}")
    with source_files(source) as (read, manifest):
        meta = json.loads(read(manifest, 1 << 20).decode("utf-8-sig"), object_pairs_hook=unique_keys)
        require(isinstance(meta, dict) and type(meta.get("version")) is int and meta["version"] == 2,
                "Expected a SOG version 2 manifest.")
        n = meta.get("count")
        require(type(n) is int and 0 < n <= max_splats, f"Expected 1..{max_splats} splats, got {n!r}.")
        require(n <= max_texels, f"{n} splats cannot fit the {max_texels} texel limit.")
        notice = read("ATTRIBUTION.txt", 65536, optional=True)
        lines = notice.decode("utf-8-sig").splitlines()[:2] if notice else []
        lines.extend(credits)
        preamble = header(n, lines, sh_camera)
        arrays = layers(meta, read, n, max_texels, sh_camera, sh_sidecar)
        if sh_sidecar:
            pin, parts = sidecar_data(arrays[-1])
            preamble = header(n, lines, sh_id=pin)

    # Stage both files before publishing. Reveal the PLY last so its companion is ready.
    temp = side_temp = None
    try:
        with tempfile.NamedTemporaryFile(dir=target.parent, suffix=".part", delete=False) as output:
            temp = Path(output.name)
            output.write(preamble)
            write_rows(output, n, *arrays)
        require(temp.stat().st_size == len(preamble) + 56 * n, "Unexpected PLY output size.")
        if sh_sidecar:
            with tempfile.NamedTemporaryFile(dir=target.parent, suffix=".part", delete=False) as output:
                side_temp = Path(output.name)
                write_sidecar(output, temp, parts)
            staged = side_temp.stat()
            require(staged.st_size == 64 + parts[1].nbytes + n * 2, "Unexpected SH output size.")
            publish(side_temp, side)
        try:
            publish(temp, target)
        except BaseException:
            if sh_sidecar:
                # Another writer may already have replaced our companion.
                try:
                    current = side.lstat()
                    if (os.path.samestat(staged, current) and staged.st_size == current.st_size and
                            staged.st_mtime_ns == current.st_mtime_ns):
                        side.unlink()
                except FileNotFoundError:
                    pass
            raise
    finally:
        for path in (temp, side_temp):
            if path is not None:
                path.unlink(missing_ok=True)
    return n


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", help=".sog ZIP, folder with meta.json, or JSON manifest")
    parser.add_argument("destination", help="new .ply file in an existing directory")
    parser.add_argument("--max-splats", type=int, default=DEFAULT_MAX_SPLATS, help="input limit (default %(default)s)")
    parser.add_argument("--max-texels", type=int, default=DEFAULT_MAX_TEXELS,
                        help="maximum pixels per texture including padding (default %(default)s)")
    parser.add_argument("--credit", action="append", default=[], help="add one PLY credit comment, repeat as needed")
    color = parser.add_mutually_exclusive_group()
    color.add_argument("--sh-camera", type=float, nargs=3, metavar=("X", "Y", "Z"),
                       help="bake higher SH bands to fixed colors from a camera in native SOG coordinates")
    color.add_argument("--sh-sidecar", action="store_true",
                       help="keep original DC colors and export directional coefficients to a matching .sogsh file")
    args = parser.parse_args(argv)
    try:
        count = convert(args.source, args.destination, max_splats=args.max_splats,
                        max_texels=args.max_texels, credits=args.credit, sh_camera=args.sh_camera,
                        sh_sidecar=args.sh_sidecar)
    except (ValueError, OSError, BadZipFile, ZlibError, EOFError, OverflowError, RecursionError,
            MemoryError, Image.DecompressionBombError) as exc:
        print(f"Conversion failed: {exc or type(exc).__name__}", file=sys.stderr)
        return 1
    print(f"Wrote {count} splats to {args.destination}")
    if args.sh_sidecar:
        print(f"Wrote directional colors to {Path(args.destination).with_suffix('.sogsh')}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
