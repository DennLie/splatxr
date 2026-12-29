"""Static, interleaved range ANS. All arrays are traversed in original order.

Each symbol advances one independent 32-bit state. The decoder sees the final
states followed by a single stack of 16-bit renormalization words. The lane
index starts at zero for each field. No padding between fields is needed.
"""
import numpy as np

PREC = 12
TOTAL = 1 << PREC
L = 1 << 16
LANES = 4096


def frequencies(counts):
    """Round proportional frequencies to TOTAL, with a slot for each used bin."""
    valid = counts > 0
    c = counts.astype(np.float64)
    c[~valid.any(1), 0] = 1
    valid = c > 0
    # Floor rare symbols at one. Use the remaining mass proportionally.
    prop = c * (TOTAL / c.sum(axis=1, keepdims=True))
    fixed = np.zeros_like(valid)
    for _ in range(c.shape[1]):
        added = (prop < 1) & valid & ~fixed
        if not added.any():
            break
        fixed |= added
        h = np.where(fixed, 0, c)
        prop = h * ((TOTAL - fixed.sum(1, keepdims=True)) / h.sum(1, keepdims=True)) + fixed
    f = np.floor(prop).astype(np.int32)
    need = TOTAL - f.sum(axis=1)
    order = np.argsort(f - prop, axis=1, kind='stable')
    r, k = np.nonzero(np.arange(f.shape[1])[None, :] < need[:, None])
    f[r, order[r, k]] += 1
    if not np.all(f.sum(1) == TOTAL) or not np.all(f[valid] > 0):
        raise ValueError('Unable to normalize entropy table.')
    return f.astype('<u2')


def model_bits(counts, freq):
    return float((counts * (PREC - np.log2(np.maximum(freq.astype('f8'), 1)))).sum())


class Encoder:
    def __init__(self, count):
        self.state = np.full(min(count, LANES), L, dtype=np.uint32)
        self.stack = []

    def push(self, symbols, freq=None, context=None, widths=None):
        """With widths, the symbols are raw low bits, up to 16 per lane."""
        if freq is not None:
            table = freq.astype(np.uint32)
            starts = np.cumsum(table, axis=1, dtype=np.uint32) - table
            stride = table.shape[1]
            table, starts = table.ravel(), starts.ravel()
        n = len(symbols)
        width = self.state.size
        for i in range((n - 1) // width * width, -1, -width):
            part = slice(i, i + width)
            v = symbols[part].astype(np.uint32, copy=False)
            state = self.state[:len(v)]
            if widths is not None:
                w = widths[part].astype(np.uint32, copy=False)
                flush = (state >> (32 - w)) != 0
            else:
                index = v if context is None else context[part].astype(np.uint32) * stride + v
                f = table[index]
                flush = (state >> (32 - PREC)) >= f
            self.stack.append(state[flush].astype('<u2').tobytes())
            state[:] = np.where(flush, state >> 16, state)
            if widths is not None:
                state[:] = (state << w) | v
            else:
                upper, rem = np.divmod(state, f)
                state[:] = (upper << PREC) + rem + starts[index]

    def finish(self):
        return self.state.astype('<u4').tobytes() + b''.join(reversed(self.stack))
