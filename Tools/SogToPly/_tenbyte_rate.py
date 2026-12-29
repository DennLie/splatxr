"""Rate/distortion model for the four non-spatial attribute groups."""
from dataclasses import dataclass
import numpy as np
from _tenbyte_ans import frequencies, model_bits

GROUPS = ('dc', 'alpha', 'scale', 'quat')
SH0 = 0.28209479177387814

TILE = 16
CTX = 32
ORDER = {'dc': (1, 0, 2), 'alpha': (0,), 'scale': (0, 1, 2), 'quat': (0, 1, 2)}
# For each output component in coding order, select the entropy context.
PREFIX = {'dc': ('none', 1, 1), 'alpha': ('none',), 'scale': ('tile', 0, 1),
          'quat': ('axis', 'axis', 'axis')}
SIZES = {'none': 1, 'tile': 17, 'axis': 4}
EXTRA = {'dc': (0, 'green2red', 'mid'), 'scale': (0, 'mid', 'small')}
SPATIAL = 7


def spatial_context(exponents, tile, col):
    if col == 0:
        return tile
    sibling = exponents[:, 0] if col == 1 else (exponents[:, 0] + exponents[:, 1]) // 2
    offset = np.clip(sibling.astype('i2') - tile + SPATIAL // 2, 0, SPATIAL - 1)
    return (tile * SPATIAL + offset).astype('u1')


def context_count(prefix, bins):
    return SIZES.get(prefix, min(bins, CTX))


def context(prefix, bins, coded, tile, omitted):
    if prefix == 'none':
        return None
    if prefix == 'axis':
        return omitted
    if prefix == 'tile':
        return tile
    if prefix == 'green2red':
        label = np.clip(2 * coded[:, 1].astype('i2') - coded[:, 0], 0, bins - 1)
    elif prefix == 'mid':
        label = (coded[:, 0].astype('u2') + coded[:, 1]) // 2
    elif prefix == 'small':
        label = np.minimum(coded[:, 0], coded[:, 1])
    else:
        label = coded[:, prefix]
    return (label.astype(np.uint16) * min(bins, CTX) // bins).astype('u1')


def hist(x, size, ctx=None, nc=1):
    index = x if ctx is None else ctx.astype(np.int32) * size + x
    return np.bincount(index, minlength=size * nc).reshape(nc, size)


def model_cost(h, freq):
    return model_bits(h, freq) + 8 * freq.nbytes


def quantizer(values, h, group):
    """Scalar bins optimized for distortion plus marginal entropy.

    An interval that occurs rarely costs few bits, so retain precision in the
    tails too. Solve exactly for each rate penalty over the ordered SOG symbols.
    The final selection uses actual context tables.
    """
    x = values.astype('f8')
    if np.any(np.diff(x) < 0):
        raise ValueError('unsorted SOG codebook')
    w = h.astype('f8') + 1.e-6
    prob = w / w.sum()
    if group == 'dc':
        rgb = x * SH0 + .5
        w *= np.where((rgb < 0.) | (rgb > 1.), .25, 1.)
        target = 2.7 / (255. * SH0)
    elif group == 'scale':
        target = .055
    elif group == 'quat':
        target = 1.5
    else:
        w *= np.sqrt(80. / np.maximum(x, 8.))
        target = 1.65
    w /= np.sum(w)

    def intervals(z):
        cs = np.r_[0., np.cumsum(z)]
        return cs[None, :] - cs[:, None]

    mass = intervals(w)
    moment = intervals(w * x)
    mean = moment / np.where(mass > 0, mass, 1.)
    square = np.maximum(0., intervals(w * x*x) - mean * moment) / (target * target)
    if group == 'alpha':
        # Preserve barely visible and nearly opaque extremes even when they
        # are rare. Exact opacity endpoints get their own bins.
        boundaries = [2, 3, 4, 5, 251, 252, 253, 254]
        if x[0] == 0:
            boundaries.append(1)
        if x[-1] == 255:
            boundaries.append(255)
        for boundary in boundaries:
            square[:boundary, boundary + 1:] = np.inf
    p = intervals(prob)
    bits = -p * np.log2(np.maximum(p, 1.e-18))
    rates = np.r_[0., np.geomspace(.001, 50., 256)]
    best = np.full((257, len(rates)), np.inf)
    link = np.zeros_like(best, dtype=np.uint16)
    best[0, :] = 0.
    for j in range(1, 257):
        trial = best[:j] + square[:j, j, None] + bits[:j, j, None] * rates
        link[j] = np.argmin(trial, axis=0)
        best[j] = trial[link[j], np.arange(len(rates))]
    labels = np.arange(256)
    seen = set()
    for r in range(-1, len(rates)):
        if r == -1:
            # Include the exact input map regardless of prefix-sum roundoff.
            ends = np.arange(257)
        else:
            endpoints = [256]
            while endpoints[-1]:
                endpoints.append(int(link[endpoints[-1], r]))
            ends = np.array(endpoints[::-1])
        k = len(ends) - 1
        if k < 12 or tuple(ends) in seen:
            continue
        seen.add(tuple(ends))
        lut = np.searchsorted(ends[1:], labels, side='right').astype('u1')
        # Re-evaluate the centroids of the chosen intervals without subtracting
        # nearly equal prefix sums. This preserves even tiny tail bins.
        book = (np.add.reduceat(w * x, ends[:-1]) / np.add.reduceat(w, ends[:-1])).astype('<f4')
        np.maximum.accumulate(book, out=book)
        error = float(np.sum(w * np.square(x - book[lut])) / (target * target))
        yield lut, book, error


@dataclass
class Choice:
    lut: np.ndarray
    book: np.ndarray
    freq: list
    bits: float
    error: float
    final_prefix: object


def candidates(s, group, tile):
    source = s.indices[group]
    h = np.bincount(source.ravel(), minlength=256)
    # Store only occupied pairs. Rebinning these avoids re-reading every
    # point for each of the candidate codebook sizes.
    pairs = []
    for col, pre in zip(ORDER[group], PREFIX[group]):
        if isinstance(pre, str):
            ctx = context(pre, 256, source, tile, s.omitted)
            nc = SIZES[pre]
        else:
            ctx, nc = source[:, pre], 256
        raw = hist(source[:, col], 256, ctx, nc)
        r, v = np.nonzero(raw)
        pairs.append((pre, r, v, raw[r, v]))
    choices = []
    for lut, book, error in quantizer(s.books[group], h, group):
        freq, bits = [], book.nbytes * 8
        k = len(book)
        for pre, r, v, counts in pairs:
            nc = context_count(pre, k)
            bucket = r if isinstance(pre, str) else lut[r].astype('i4') * nc // k
            joint = np.bincount(bucket * k + lut[v], weights=counts, minlength=k * nc).reshape(nc, k)
            f = frequencies(joint)
            bits += model_cost(joint, f)
            freq.append(f)
        choices.append(Choice(lut, book, freq, bits / len(s), error * source.shape[1], PREFIX[group][-1]))
    return choices


class Analysis:
    def __init__(self, source):
        self.source = source
        n = len(source)
        # Signed modular first differences give exact positions with up to 16
        # bits for the payload even across jumps between distant SOG regions.
        d = np.diff(source.position, axis=0, prepend=np.zeros((1, 3), dtype='u2')).view('i2')
        z = ((d << 1) ^ (d >> 15)).astype('u2')
        exp_lut = np.floor(np.log2(np.arange(1, 65537, dtype='f8'))).astype('u1')
        self.exponents = exp_lut[z]
        self.low = (z.astype('u4') + 1 - (np.uint32(1) << self.exponents.astype('u4'))).astype('u2')
        d = z = None
        tmp = np.pad(self.exponents, ((0, -n % TILE), (0, 0)), mode='edge')
        self.tiles = np.rint(tmp.reshape(-1, TILE * 3).mean(1)).astype('u1')
        self.tile = np.repeat(self.tiles, TILE)[:n]
        hists = [hist(self.tiles, 17)]
        hists.extend(hist(v, 17, spatial_context(self.exponents, self.tile, i),
                          17 if i == 0 else 17 * SPATIAL) for i, v in enumerate(self.exponents.T))
        hists.append(hist(source.omitted, 4))
        self.fixed = [frequencies(h) for h in hists]
        self.spatial_bits = (sum(model_cost(h, f) for h, f in zip(hists[:4], self.fixed[:4]))
                             + self.exponents.sum()) / n
        self.axis_bits = model_cost(hists[-1], self.fixed[-1]) / n
        self.options = {g: candidates(source, g, self.tile) for g in GROUPS}
        self.tuned = {}

    def refine(self, base):
        chosen = dict(base)
        for g, candidates_ in EXTRA.items():
            q = base[g]
            key = g, id(q)
            if key not in self.tuned:
                bins = len(q.book)
                symbols = q.lut[self.source.indices[g]]
                trials = {}
                for pre in (q.final_prefix,) + candidates_:
                    c = context(pre, bins, symbols, self.tile, self.source.omitted)
                    h = hist(symbols[:, 2], bins, c, context_count(pre, bins))
                    f = frequencies(h)
                    trials[pre] = (model_cost(h, f), f)
                pre = min(trials, key=lambda p: trials[p][0])
                rate, freq = trials[pre]
                bits = q.bits + (rate - trials[q.final_prefix][0]) / len(self.source)
                self.tuned[key] = Choice(q.lut, q.book, q.freq[:-1] + [freq], bits, q.error, pre)
            chosen[g] = self.tuned[key]
        return chosen

    def select(self, max_bytes, overhead):
        """Minimize normalized attribute distortion for a fixed total bit budget."""
        n = len(self.source)
        budget = 8. * (max_bytes - overhead) / n - self.spatial_bits - self.axis_bits
        if sum(min(q.bits for q in opts) for opts in self.options.values()) > budget:
            raise ValueError('Byte budget is too small for this scene. Increase --max-bytes.')

        def point(lam):
            return {g: min(opts, key=lambda q: q.error + lam*q.bits) for g, opts in self.options.items()}

        def cost(conf):
            return sum(q.bits for q in conf.values())

        lo, hi = 0., 1.
        for _ in range(80):
            if cost(point(hi)) <= budget:
                break
            hi *= 2.
        else:
            return {g: min(opts, key=lambda q: q.bits) for g, opts in self.options.items()}
        for _ in range(42):
            mid = (lo + hi) / 2.
            if cost(point(mid)) > budget:
                lo = mid
            else:
                hi = mid
        conf = point(hi)
        # Spend any gap left by discrete jumps in the Lagrangian solution.
        while True:
            swaps = [(conf[g].error - q.error, g, i) for g, opts in self.options.items()
                     for i, q in enumerate(opts) if q.error < conf[g].error
                     and cost(conf) - conf[g].bits + q.bits <= budget]
            if not swaps:
                break
            _, g, i = max(swaps)
            conf[g] = self.options[g][i]
        return conf
