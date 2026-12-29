"""Encode a SOG v2 scene as a compact Unity preparation source on the PC."""
import argparse
from dataclasses import dataclass
import binascii
import hashlib
import json
import os
from pathlib import Path
import struct
import sys
import tempfile
from zipfile import BadZipFile
from zlib import error as ZlibError

if __name__ == '__main__':
    os.environ['OPENBLAS_NUM_THREADS'] = '1'
    os.environ['MKL_NUM_THREADS'] = '1'

import numpy as np
from PIL import Image
import sog_to_ply as sog
from _tenbyte_ans import Encoder, LANES
from _tenbyte_rate import Analysis, GROUPS, ORDER, EXTRA, PREFIX, context, spatial_context

MAGIC = b'TB29\x01\x00\x00\x00'
HEADER = struct.Struct('<8sIII')
DIRECTIONAL = struct.Struct('<8sIIIII')
SH_MAGIC = b'TBSH29\x01\x00'
MAX_BYTES = 128 * 1024 * 1024


@dataclass
class Source:
    header: dict
    position: np.ndarray
    omitted: np.ndarray
    indices: dict
    books: dict

    def __len__(self):
        return len(self.position)


def _header(source, choices):
    head = dict(source.header, bins=[len(choices[g].book) for g in GROUPS],
                predictive=[choices[g].final_prefix for g in EXTRA])
    raw = json.dumps(head, allow_nan=False, ensure_ascii=False, sort_keys=True, separators=(',', ':')).encode('utf-8')
    sog.require(len(raw) <= 16384, 'Attribution and metadata exceed 16 KiB.')
    return raw


def _base(a, max_bytes):
    s = a.source
    n = len(s)
    overhead = 4 * min(n, LANES) + HEADER.size + len(_header(s, {g: a.options[g][-1] for g in GROUPS}))
    # Each final ANS state contains up to 16 useful bits. The initial reserve
    # charges all 32. A missed budget triggers a stricter complete encode.
    baseline = a.select(max_bytes, overhead + 32)
    tuned = a.refine(baseline)
    spare = int(sum(baseline[g].bits - tuned[g].bits for g in EXTRA) * n / 8.)
    for _ in range(4):
        choices = a.refine(a.select(max_bytes, overhead + 32 - spare))
        head = _header(s, choices)
        q = choices['quat']
        xyz = (q.book[q.lut].astype('f8') / 255. - .5) * np.sqrt(2.)
        for start in range(0, n, 65536):
            v = xyz[s.indices['quat'][start:start+65536]]
            sog.require(np.all(np.sum(v*v, axis=1) < 1.),
                        'Rotation budget too low. Increase --max-bytes.')
        books = b''.join(choices[g].book.tobytes() for g in GROUPS)
        models = a.fixed + [f for g in GROUPS for f in choices[g].freq]
        tables = b''.join(f.tobytes() for f in models)
        writer = Encoder(n)
        for g in reversed(GROUPS):
            choice = choices[g]
            bins = len(choice.book)
            symbols = choice.lut[s.indices[g]]
            prefixes = PREFIX[g][:-1] + (choice.final_prefix,)
            for col, pre, f in reversed(list(zip(ORDER[g], prefixes, choice.freq))):
                writer.push(symbols[:, col], f, context(pre, bins, symbols, a.tile, s.omitted))
        writer.push(s.omitted, a.fixed[-1])
        for col in reversed(range(3)):
            exp = a.exponents[:, col]
            writer.push(a.low[:, col], widths=exp)
            writer.push(exp, a.fixed[col + 1], spatial_context(a.exponents, a.tile, col))
        writer.push(a.tiles, a.fixed[0])
        payload = writer.finish()
        body = head + books + tables + payload
        data = HEADER.pack(MAGIC, len(head), len(body), binascii.crc32(body)) + body
        if len(data) <= max_bytes:
            return data
        spare = max(0, spare - (len(data) - max_bytes + 256))
        if not spare:
            overhead += 256
    raise ValueError('size target missed after four attempts')


def nearest(points, centers):
    result = np.empty(len(points), dtype=np.int32)
    prior = np.sum(centers * centers, axis=1)
    twice = centers.T * 2.
    for i in range(0, len(points), 2048):
        rows = slice(i, i + 2048)
        affinity = points[rows] @ twice
        affinity -= prior
        result[rows] = np.argmax(affinity, axis=1)
    return result


def reduce_palette(palette, counts):
    """Deterministic weighted binary splitting, then Lloyd refinement.

    Every original SOG table row is weighted by its actual usage. Splits start
    on the largest within-cluster variance. No random training subset is used.
    """
    x = np.ascontiguousarray(palette.reshape(len(palette), 45), dtype='f4')
    assignment = np.zeros(len(x), dtype=np.int32)
    centers = np.average(x, axis=0, weights=counts)[None, :].astype('f4')
    for _ in range(8):
        k = len(centers)
        dev = x - centers[assignment]
        var = np.stack([np.bincount(assignment, weights=col * col * counts, minlength=k)
                        for col in dev.T], axis=1) / np.maximum(1, np.bincount(assignment, weights=counts, minlength=k))[:, None]
        split = np.argmax(var, axis=1)
        displacement = np.zeros_like(centers)
        displacement[np.arange(k), split] = .65 * np.sqrt(var[np.arange(k), split])
        centers = np.vstack([centers - displacement, centers + displacement])
        for _ in range(8):
            assignment = nearest(x, centers)
            mass = np.bincount(assignment, weights=counts, minlength=2*k)
            moment = np.stack([np.bincount(assignment, weights=col * counts, minlength=2*k)
                               for col in x.T], axis=1)
            np.divide(moment, mass[:, None], out=centers, where=mass[:, None] > 0)
    rounded = np.clip(centers, -127., 127.).astype('<f2').astype('f4')
    return nearest(x, rounded), rounded.reshape(256, 15, 3)


def _directional(profile):
    rows, width, _ = profile.centroids.shape
    table = np.zeros((rows, 15, 3), dtype='f4')
    table[:, :width] = profile.codebook[profile.centroids]
    sog.require(np.max(np.abs(table)) <= 127., 'SH coefficients must fit [-127, 127].')
    counts = np.bincount(profile.labels, minlength=rows)
    used = counts > 0
    slots = int(used.sum())
    if slots <= 256:
        palette = np.zeros((256, 15, 3), dtype='f4')
        palette[:slots] = table[used]
        assignment = np.arange(slots)
    else:
        assignment, palette = reduce_palette(table[used], counts[used])
    lookup = np.zeros(rows, dtype='u1')
    lookup[used] = assignment
    return palette.astype('<f2').tobytes() + lookup[profile.labels].tobytes()


def _read(source, directional, credits):
    source = Path(source)
    if source.is_file() and source.suffix.lower() == '.sog':
        sog.require(source.stat().st_size <= 512 * 1024**2, 'SOG archive exceeds 512 MiB.')
    with sog.source_files(source) as (read, manifest):
        raw = read(manifest, 1 << 20)
        meta = json.loads(raw.decode('utf-8-sig'), object_pairs_hook=sog.unique_keys)
        sog.require(isinstance(meta, dict) and type(meta.get('version')) is int and meta['version'] == 2,
                    'Expected a SOG version 2 manifest.')
        n = meta.get('count')
        sog.require(type(n) is int and 1 <= n <= sog.DEFAULT_MAX_SPLATS,
                    f'Expected 1..{sog.DEFAULT_MAX_SPLATS} original splats.')
        sog.require(not directional or meta.get('shN') is not None,
                    'A .tbsh requires higher-order SH data (shN). Use .tb29 for base color only.')
        notice = read('ATTRIBUTION.txt', 16384, optional=True)
        attribution = [notice.decode('utf-8-sig')] if notice else []
        attribution.extend(credits)
        sog.require(all(isinstance(line, str) for line in attribution), 'Expected text credits.')
        arrays = sog.layers(meta, read, n, sog.DEFAULT_MAX_TEXELS, sh_sidecar=directional)
    lo, hi, levels, palette, lower, upper, scales, rgba, rotations, profile = arrays
    sog.require(np.max(np.abs([lo, hi])) <= 40., 'Signed-log position bounds must fit [-40, 40].')
    sog.require(levels.min() >= -40. and levels.max() <= 20., 'Log scale must fit [-40, 20].')
    sog.require(np.abs(palette).max() <= 1000., 'DC coefficient must fit [-1000, 1000].')
    for start in range(0, n, 65536):
        sog.quaternion(rotations[start:start+65536], start)
    notes = 'SOG v2 to TB29. Original order, quantized base color, opacity, scales and rotations. '
    notes += '256-entry directional palette.' if directional else 'DC only.'
    header = dict(name='scan', count=n, bounds=[lo.tolist(), hi.tolist()], changes=notes,
                  attribution='\n'.join(attribution), source_manifest=hashlib.sha256(raw).hexdigest())
    position = lower.astype('u2') | (upper.astype('u2') << 8)
    indices = dict(dc=rgba[:, :3], alpha=rgba[:, 3:], scale=scales, quat=rotations[:, :3])
    alpha = indices['alpha']
    books = dict(dc=palette, scale=levels, quat=np.arange(256, dtype='f4'),
                 alpha=np.clip(np.arange(256, dtype='f4'), alpha.min(), alpha.max()))
    # SOG palettes may be unordered. Move the symbols with their values.
    for key in ('dc', 'scale'):
        order = np.argsort(books[key], kind='stable')
        books[key] = books[key][order]
        indices[key] = np.argsort(order).astype('u1')[indices[key]]
    return Source(header, position, rotations[:, 3] - 252, indices, books), profile


def encode(source, *, directional=True, max_bytes=None, credits=()):
    """Return the number of originals and a complete v1 file in memory."""
    sog.require(type(directional) is bool, 'Expected a boolean directional flag.')
    sog.require(max_bytes is None or type(max_bytes) is int and 0 < max_bytes <= MAX_BYTES,
                f'Expected --max-bytes between 1 and {MAX_BYTES}.')
    scan, profile = _read(source, directional, credits)
    n = len(scan)
    limit = max_bytes if max_bytes is not None else max(10 * n, 256 * 1024)
    extra = 0 if profile is None else DIRECTIONAL.size + 256 * 45 * 2 + n
    sog.require(limit >= extra + 8192, 'Byte budget too small for tables. Increase --max-bytes.')
    data = _base(Analysis(scan), limit - extra)
    if profile is not None:
        payload = data + _directional(profile)
        data = DIRECTIONAL.pack(SH_MAGIC, len(data), 8, 256 * 45 * 2, n, binascii.crc32(payload)) + payload
    sog.require(len(data) <= limit, 'Final file exceeds --max-bytes.')
    return n, data


def convert(source, destination, *, max_bytes=None, credits=()):
    """Publish a complete .tbsh or .tb29 file. Return the number of originals."""
    target = Path(destination)
    suffix = target.suffix.lower()
    sog.require(suffix in ('.tbsh', '.tb29'), 'Expected a .tbsh or .tb29 destination.')
    sog.basename(target.name)
    if os.path.lexists(target):
        raise FileExistsError(f'Refusing to overwrite {target}')
    sog.require(target.parent.is_dir(), 'Output directory must exist.')
    n, data = encode(source, directional=suffix == '.tbsh', max_bytes=max_bytes, credits=credits)
    temp = None
    try:
        with tempfile.NamedTemporaryFile(dir=target.parent, suffix='.part', delete=False) as output:
            temp = Path(output.name)
            output.write(data)
        sog.require(temp.stat().st_size == len(data), 'Incomplete compact output.')
        if os.name == 'nt':
            os.rename(temp, target)
        else:
            os.link(temp, target)
    finally:
        if temp is not None:
            temp.unlink(missing_ok=True)
    return n


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('source', help='local .sog, folder or JSON manifest')
    parser.add_argument('destination', help='new .tbsh (directional) or .tb29 (DC only) file')
    parser.add_argument('--max-bytes', type=int, help='total file limit in bytes, including all tables')
    parser.add_argument('--credit', action='append', default=[], help='additional attribution, repeat as needed')
    args = parser.parse_args(argv)
    try:
        count = convert(args.source, args.destination, max_bytes=args.max_bytes, credits=args.credit)
        size = Path(args.destination).stat().st_size
    except (ValueError, OSError, BadZipFile, ZlibError, EOFError, OverflowError, RecursionError,
            MemoryError, Image.DecompressionBombError) as exc:
        print(f'Compact conversion failed: {exc or type(exc).__name__}', file=sys.stderr)
        return 1
    print(f'{count} originals, {size} bytes ({size/count:.3f} bytes/original) in {args.destination}')
    return 0


if __name__ == '__main__':
    raise SystemExit(main())
