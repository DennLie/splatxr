"""Local synthetic SOG v2 fixtures. No downloaded data or network access."""
from contextlib import redirect_stderr, redirect_stdout
import hashlib
import io
import json
import math
from pathlib import Path
import stat
import struct
import tempfile
import unittest
from unittest.mock import patch
import warnings
from zipfile import ZipFile, ZipInfo, ZIP_DEFLATED

import numpy as np
from PIL import Image

import sog_to_ply as sog


def reference_basis(unit, bands):
    """Construct normalized real harmonics independently from derivatives of P_l."""
    x, y, z = unit.T
    phi = np.arctan2(y, x)
    result = []
    for degree in range(1, bands + 1):
        legendre = np.polynomial.Legendre.basis(degree)
        for m in range(-degree, degree + 1):
            k = abs(m)
            d = legendre.deriv(k)(z) * (-np.hypot(x, y))**k
            amplitude = math.sqrt((2*degree + 1) * math.factorial(degree-k) /
                                  (4 * math.pi * math.factorial(degree+k)))
            if m:
                trig = np.cos if m > 0 else np.sin
                d *= math.sqrt(2) * trig(k * phi)
            result.append(amplitude * d)
    return np.column_stack(result)


class ConversionTests(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory(dir=Path(__file__).parent)
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name)
        self.src = self.root / "source"
        self.src.mkdir()
        self.out = self.root / "test scene.ply"
        self.manifest = self.src / "meta.json"
        self.bundle = self.root / "archive.sog"
        self.info = {
            "version": 2, "count": 4,
            "means": {"mins": [-1, 0, 0], "maxs": [1, 2, 0], "files": ["low.webp", "high.webp"]},
            "quats": {"files": ["q.webp"]},
            "scales": {"files": ["s.webp"], "codebook": [i / 64 - 4 for i in range(256)]},
            "sh0": {"files": ["c.webp"], "codebook": [i / 16 - 2 for i in range(256)]},
        }
        self.meta()
        self.layer("low", [[0, 1, 0], [255, 0, 0], [31, 9, 0], [0, 255, 0]])
        self.layer("high", [[0, 0, 0], [255, 1, 0], [100, 0, 0], [0, 255, 0]])
        self.layer("s", [[0, 64, 128]] * 4)
        self.layer("q", [[127, 128, 132, 252 + i] for i in range(4)])
        self.layer("c", [[1, 32, 255, a] for a in (1, 128, 255, 0)])

    def layer(self, name, data, lossless=True):
        arr = np.asarray(data, dtype="u1")
        if arr.ndim == 2:
            arr = arr[None, :, :]
        Image.fromarray(arr).save(self.src / (name + ".webp"), lossless=lossless, exact=True)

    def meta(self):
        self.manifest.write_text(json.dumps(self.info), encoding="utf-8")

    def archive(self):
        with ZipFile(self.bundle, "w", ZIP_DEFLATED) as z:
            for path in self.src.iterdir():
                z.write(path, path.name)

    def clean(self):
        self.assertFalse(self.out.exists())
        self.assertFalse(list(self.root.glob("*.part")))

    def profile(self, bands=1, count=1, labels=(0, 0, 0, 0)):
        self.info["means"].update(mins=[0]*3, maxs=[0]*3)
        self.info["shN"] = {"bands": bands, "count": count, "codebook": [i / 64 for i in range(256)],
                            "files": ["centroids.webp", "labels.webp"]}
        self.meta()
        self.layer("c", [[32, 32, 32, a] for a in (1, 128, 255, 0)])
        self.layer("labels", [[i % 256, i // 256, 91] for i in labels])
        table = np.zeros(((count+63)//64, 64*((bands+1)**2 - 1), 3), "u1")
        self.layer("centroids", table)
        return table

    def read_rows(self):
        payload = self.out.read_bytes().split(b"end_header\n", 1)[1]
        return np.frombuffer(payload, "<f4").reshape(-1, 14)

    @property
    def side(self):
        return self.out.with_suffix(".sogsh")

    def check_side(self, expected, labels):
        ply = self.out.read_bytes()
        data = self.side.read_bytes()
        k = self.info["shN"]["count"]
        bands = self.info["shN"]["bands"]
        n = len(labels)
        self.assertEqual(len(data), 64 + k * 180 + n * 2)
        self.assertEqual(struct.unpack_from("<8sIIIIQ", data), (b"SXRSOGSH", 1, n, k, bands, len(ply)))
        self.assertEqual(data[32:64], hashlib.sha256(ply).digest())
        pin = hashlib.sha256(data[:24] + data[64:]).hexdigest()
        marker = f"obj_info SplatXR-SOGSH 1 {pin}\n".encode()
        self.assertEqual(ply.count(marker), 1)
        self.assertNotIn(b"f_rest", ply)
        got = np.frombuffer(data, "<f4", offset=64, count=k*45).reshape(k, 3, 15)
        width = (bands+1)**2 - 1
        np.testing.assert_array_equal(got[:, :, :width], expected.transpose(0, 2, 1))
        self.assertTrue((got[:, :, width:] == 0).all())
        self.assertEqual(data[64 + k * 180:], np.asarray(labels, "<u2").tobytes())
        return ply.replace(marker, b"")

    def test_sidecar_all_degrees_partial_palette_padding_and_dc_identity(self):
        for bands in (1, 2, 3):
            with self.subTest(bands=bands):
                self.info["count"] = 3
                ids = [256, 63, 64]
                table = self.profile(bands, 257, [*ids, 65535])
                table[:] = np.random.default_rng(bands).integers(0, 256, table.shape, dtype="u1")
                self.layer("centroids", table)
                self.info["shN"]["codebook"] = [(j-192)/64 for j in range(256)]
                self.meta()
                self.archive()
                with warnings.catch_warnings():
                    warnings.simplefilter("error")
                    self.assertEqual(sog.convert(self.bundle, self.out, sh_sidecar=True), 3)
                entries = table.reshape(-1, (bands+1)**2-1, 3)[:257]
                dc = self.check_side((entries.astype("f4")-192)/64, ids)
                side = self.side.read_bytes()
                self.side.unlink()
                self.out.unlink()
                with self.assertWarnsRegex(UserWarning, "higher-order"):
                    sog.convert(self.src, self.out)
                self.assertEqual(self.out.read_bytes(), dc)
                self.assertFalse(self.side.exists())
                self.out.unlink()
                with redirect_stdout(io.StringIO()) as log:
                    self.assertEqual(sog.main([str(self.manifest), str(self.out), "--sh-sidecar"]), 0)
                self.assertIn(".sogsh", log.getvalue())
                self.assertEqual(self.side.read_bytes(), side)
                self.out.unlink()
                self.side.unlink()

    def test_sidecar_last_label_crosses_batch_boundary(self):
        n = 65537
        self.info["count"] = n
        table = self.profile(3, 65536)
        table[-1, -1] = [255, 31, 79]
        self.layer("centroids", table)
        data = np.full((257, 256, 4), [128, 128, 128, 252], dtype="u1")
        for key in ("high", "low", "s", "c", "q"):
            self.layer(key, data)
        data[:, :, :2] = 0
        data[256, 0, :2] = 255
        self.layer("labels", data)
        self.assertEqual(sog.convert(self.src, self.out, sh_sidecar=True), n)
        indices = np.zeros(n, dtype="<u2")
        indices[-1] = 65535
        self.check_side(table.reshape(65536, 15, 3).astype("f4") / 64, indices)

    def test_sidecar_binds_changed_sh_even_with_identical_dc(self):
        table = self.profile()
        sog.convert(self.src, self.out, sh_sidecar=True)
        before, data = self.out.read_bytes(), self.side.read_bytes()
        self.out.unlink()
        self.side.unlink()
        table[0, 1] = [1, 2, 3]
        self.layer("centroids", table)
        sog.convert(self.src, self.out, sh_sidecar=True)
        after = self.out.read_bytes()
        self.assertEqual(before.split(b"end_header\n")[1], after.split(b"end_header\n")[1])
        self.assertNotEqual(before, after)
        self.assertNotEqual(data[32:64], self.side.read_bytes()[32:64])

    def test_sidecar_requires_sh_and_excludes_camera(self):
        with self.assertRaisesRegex(ValueError, "requires higher-order"):
            sog.convert(self.src, self.out, sh_sidecar=True)
        self.profile()
        with self.assertRaises(ValueError):
            sog.convert(self.src, self.out, sh_camera=[1, 2, 3], sh_sidecar=True)
        for bad in (1, "yes", None, self.side):
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                sog.convert(self.src, self.out, sh_sidecar=bad)
        with redirect_stderr(io.StringIO()), self.assertRaises(SystemExit) as exc:
            sog.main([str(self.src), str(self.out), "--sh-sidecar", "--sh-camera", "1", "2", "3"])
        self.assertEqual(exc.exception.code, 2)
        self.clean()
        self.assertFalse(self.side.exists())

    def test_sidecar_rejects_bad_label_unusable_palette_and_long_header(self):
        self.profile(count=2, labels=[0, 0, 0, 2])
        with self.assertRaisesRegex(ValueError, "SH label"):
            sog.convert(self.src, self.out, sh_sidecar=True)
        table = self.profile(count=2)
        # A bad coefficient in an unused but declared entry also fails.
        table[0, 5, 0] = 5
        self.layer("centroids", table)
        self.info["shN"]["codebook"][5] = -128
        self.meta()
        with self.assertRaisesRegex(ValueError, "127"):
            sog.convert(self.src, self.out, sh_sidecar=True)
        self.profile()
        credit = "x" * (65536 - len(sog.header(4, ["x"])))
        with self.assertRaisesRegex(ValueError, "header"):
            sog.convert(self.src, self.out, credits=[credit], sh_sidecar=True)
        self.clean()
        self.assertFalse(self.side.exists())

    def test_sidecar_refuses_overwrite_and_cleans_failed_staging(self):
        self.profile()
        self.side.write_bytes(b"keep")
        with self.assertRaises(FileExistsError):
            sog.convert(self.src, self.out, sh_sidecar=True)
        self.assertEqual(self.side.read_bytes(), b"keep")
        self.clean()
        self.side.unlink()
        with patch.object(sog, "write_sidecar", side_effect=OSError("full")), self.assertRaises(OSError):
            sog.convert(self.src, self.out, sh_sidecar=True)
        self.clean()
        self.assertFalse(self.side.exists())

    def test_sidecar_keeps_input_and_decoder_checks(self):
        self.profile()
        for field, value in [("version", 1), ("model", "2dgs"), ("count", True)]:
            self.manifest.write_text(json.dumps({**self.info, field: value}), encoding="utf-8")
            with self.subTest(field=field), self.assertRaises(ValueError):
                sog.convert(self.src, self.out, sh_sidecar=True)
        self.meta()
        with patch.object(sog.features, "version", return_value="1.3.1"), patch.object(sog.Image, "open") as opened:
            with self.assertRaisesRegex(ValueError, "libwebp"):
                sog.convert(self.src, self.out, sh_sidecar=True)
            opened.assert_not_called()
        self.layer("labels", [[0, 0, 0]] * 4, lossless=False)
        with self.assertRaisesRegex(ValueError, "lossless"):
            sog.convert(self.src, self.out, sh_sidecar=True)
        self.info["shN"]["files"][0] = "../other.webp"
        self.meta()
        with self.assertRaisesRegex(ValueError, "filename"):
            sog.convert(self.src, self.out, sh_sidecar=True)
        self.clean()
        self.assertFalse(self.side.exists())

    def test_sidecar_credit_cannot_make_a_declaration(self):
        self.profile()
        credit = "obj_info SplatXR-SOGSH 1 " + "a" * 64
        sog.convert(self.src, self.out, credits=[credit], sh_sidecar=True)
        header = self.out.read_bytes().split(b"end_header\n", 1)[0].splitlines()
        self.assertEqual(sum(line.startswith(b"obj_info ") for line in header), 1)
        self.assertIn(b"comment " + credit.encode(), header)

    def test_sidecar_late_collisions_preserve_new_files(self):
        self.profile()
        publish = sog.publish
        for conflict, replace in [(self.side, False), (self.out, False), (self.out, True)]:
            with self.subTest(conflict=conflict, replace=replace):
                def race(temp, target):
                    if target == conflict:
                        if replace:
                            self.side.unlink()
                            self.side.write_bytes(b"replacement")
                        target.write_bytes(b"other")
                    publish(temp, target)
                with patch.object(sog, "publish", race), self.assertRaises(FileExistsError):
                    sog.convert(self.src, self.out, sh_sidecar=True)
                self.assertEqual(conflict.read_bytes(), b"other")
                conflict.unlink()
                if replace:
                    self.assertEqual(self.side.read_bytes(), b"replacement")
                    self.side.unlink()
                self.clean()
                self.assertFalse(self.side.exists())

    def test_manifest_directory_and_zip_match(self):
        (self.src / "ATTRIBUTION.txt").write_text("Author \u2014 Source\nLicense\n", encoding="utf-8")
        self.archive()
        blobs = []
        for path in (self.src, self.manifest, self.bundle):
            self.assertEqual(4, sog.convert(path, self.out, credits=["Test credit"]))
            blobs.append(self.out.read_bytes())
            self.out.unlink()
        self.assertEqual(blobs[0], blobs[1])
        self.assertEqual(blobs[0], blobs[2])
        header, payload = blobs[0].split(b"end_header\n", 1)
        self.assertIn(b"comment Author - Source\ncomment License\ncomment Test credit\n", header)
        self.assertIn(b"element vertex 4\n", header)
        self.assertIn(b"property float opacity\nproperty float scale_0\n", header)
        self.assertEqual(len(payload), 4 * 56)
        rows = np.frombuffer(payload, "<f4").reshape(-1, 14)
        np.testing.assert_allclose(rows[:2, 0], [1 - np.e, np.e - 1], rtol=1e-6)
        np.testing.assert_allclose(rows[:, 1], np.expm1(np.array([1., 256., 9., 65535.]) * 2 / 65535), rtol=1e-6)
        # A completely transparent texel still stores the DC codes in its RGB bytes.
        np.testing.assert_equal(rows[:, 3:6], np.tile([-1.9375, 0., 13.9375], (4, 1)))
        np.testing.assert_allclose(rows[:, 6], [-np.log(254), np.log(128/127), np.inf, -np.inf], rtol=1e-6)
        np.testing.assert_equal(rows[0, 7:10], [-4., -3., -2.])
        np.testing.assert_equal(rows[:, 10:].argmax(axis=1), np.arange(4))
        np.testing.assert_allclose(np.linalg.norm(rows[:, 10:], axis=1), 1., atol=1e-6)

    def test_higher_bands_warn_once_and_keep_only_dc(self):
        self.info["shN"] = {"bands": 1, "count": 1, "codebook": [0] * 256,
                            "files": ["centroids.webp", "labels.webp"]}
        self.layer("centroids", [[0, 0, 0]] * (64 * 3))
        self.layer("labels", [[0, 0, 0]] * 4)
        self.meta()
        self.archive()
        with self.assertWarnsRegex(UserWarning, "higher-order spherical harmonic") as caught:
            sog.convert(self.bundle, self.out)
        self.assertEqual(len(caught.warnings), 1)
        self.assertNotIn(b"f_rest", self.out.read_bytes())
        # Golden file from the original converter, including all header bytes.
        self.assertEqual(hashlib.sha256(self.out.read_bytes()).hexdigest(),
                         "d8fde7eb952ff49b4fe3f8423f2e3d74370c055ecb05d53b9cd36448b82ce7de")

    def test_sh_basis_all_orders_against_legendre_derivatives(self):
        rays = np.vstack((np.eye(3), -np.eye(3), np.random.default_rng(42).standard_normal((64, 3))))
        unit = rays / np.linalg.norm(rays, axis=1, keepdims=True)
        for bands, k in enumerate((3, 8, 15), 1):
            with self.subTest(bands=bands):
                actual = np.column_stack(list(sog.dc_basis(unit, k))) / math.sqrt(4*math.pi)
                np.testing.assert_allclose(actual, reference_basis(unit, bands), atol=2e-15, rtol=2e-14)

    def test_sh_native_camera_direction_color_floor_and_highlights(self):
        table = self.profile()
        # All centers are zero. With the eye on +X, basis index 2 is positive.
        table[0, 2] = [32, 64, 128]
        self.layer("centroids", table)
        # Red starts below the color floor but receives a positive SH contribution.
        self.layer("c", [[0, 32, 32, a] for a in (0, 1, 128, 255)])
        for sign in (-1, 1):
            with self.subTest(sign=sign):
                sog.convert(self.src, self.out, sh_camera=(sign, 0, 0))
                dc = self.read_rows()[:, 3:6]
                expected = np.array([-2., 0, 0]) + sign * math.sqrt(3) * np.array([.5, 1, 2])
                np.testing.assert_allclose(dc, np.tile(np.maximum(-math.sqrt(math.pi), expected), (4, 1)),
                                           rtol=1e-6)
                self.out.unlink()

    def test_sh_labels_include_last_16bit_entry_and_every_band(self):
        ids = [63, 64, 256, 65535]
        camera = np.array([2., -4., 1.])
        unit = -camera[None, :] / np.linalg.norm(camera)
        for bands in (1, 2, 3):
            with self.subTest(bands=bands):
                table = self.profile(bands, 65536, ids)
                # Interleaved RGB coefficients, different for every entry and band.
                count = (bands+1)**2 - 1
                codes = np.random.default_rng(bands).integers(0, 16, (4, count, 3), dtype="u1")
                for i, index in enumerate(ids):
                    base = index % 64 * count
                    table[index // 64, base:base+count] = codes[i]
                self.layer("centroids", table)
                sog.convert(self.src, self.out, sh_camera=camera)
                ref = reference_basis(unit, bands)[0] @ (codes / 64.) * math.sqrt(4*math.pi)
                np.testing.assert_allclose(self.read_rows()[:, 3:6], ref, atol=1e-7)
                self.out.unlink()

    def test_sh_cli_matches_api_and_preserves_every_other_field(self):
        table = self.profile(2)
        table[0, 7] = [22, 32, 45]
        self.layer("centroids", table)
        self.archive()
        with self.assertWarnsRegex(UserWarning, "higher-order"):
            sog.convert(self.src, self.out)
        baseline = self.read_rows()
        self.out.unlink()
        with warnings.catch_warnings():
            warnings.simplefilter("error")
            sog.convert(self.manifest, self.out, sh_camera=[-2, 0, 1])
        first = self.out.read_bytes()
        self.assertIn(b"SH baked to DC at SOG camera -2 0 1", first)
        rows = self.read_rows()
        self.assertFalse(np.array_equal(rows[:, 3:6], baseline[:, 3:6]))
        for section in (slice(3), slice(6, None)):
            self.assertEqual(rows[:, section].tobytes(), baseline[:, section].tobytes())
        self.out.unlink()
        with redirect_stdout(io.StringIO()) as log:
            self.assertEqual(sog.main([str(self.bundle), str(self.out), "--sh-camera", "-2", "0", "1"]), 0)
        self.assertIn("Wrote 4 splats", log.getvalue())
        self.assertEqual(self.out.read_bytes(), first)
        self.bundle.unlink()  # Closed even on Windows.
        self.out.unlink()
        self.clean()

    def test_sh_missing_invalid_or_nonfinite_camera(self):
        with self.assertRaisesRegex(ValueError, "requires higher-order"):
            sog.convert(self.src, self.out, sh_camera=(0, 0, 1))
        self.profile()
        for eye in [(1, 0), [True, 1., 0], [1, 0, np.inf], (1., np.nan, 0), "000", np.zeros((3, 1))]:
            with self.subTest(eye=eye), self.assertRaisesRegex(ValueError, "finite SOG coordinates"):
                sog.convert(self.src, self.out, sh_camera=eye)
            self.clean()
        cli = [str(self.src), str(self.out), "--sh-camera"]
        with redirect_stderr(io.StringIO()) as err:
            self.assertEqual(sog.main(cli + ["0", "nan", "-2"]), 1)
            self.assertIn("finite SOG coordinates", err.getvalue())
            with self.assertRaises(SystemExit) as exc:
                sog.main(cli + ["1", "0"])
            self.assertEqual(exc.exception.code, 2)
        self.clean()

    def test_sh_rejects_bad_metadata_and_textures_even_when_requested(self):
        self.profile()
        block = self.info["shN"]
        for key, bad in [("count", True), ("count", 65537), ("bands", 4), ("bands", 1.0),
                         ("codebook", [0.]*255), ("codebook", [float("nan")]*256),
                         ("codebook", [1e100]*256), ("files", ["c.webp", "labels.webp"])]:
            corrupt = {**self.info, "shN": {**block, key: bad}}
            self.manifest.write_text(json.dumps(corrupt), encoding="utf-8")
            with self.subTest(key=key), self.assertRaises(ValueError):
                sog.convert(self.src, self.out, sh_camera=(1., 2., 3.))
            self.clean()
        self.meta()
        for name, count, lossless in [("centroids", 191, True), ("centroids", 192, False),
                                      ("labels", 5, True), ("labels", 4, False)]:
            self.profile()
            self.layer(name, [[0, 0, 0]] * count, lossless=lossless)
            with self.subTest(layer=name, count=count), self.assertRaises(ValueError):
                sog.convert(self.src, self.out, sh_camera=(1., 2., 3.))
            self.clean()

    def test_sh_invalid_label_padding_and_zip_handles(self):
        self.profile(count=2, labels=[0, 0, 1, 2])
        self.archive()
        with self.assertRaisesRegex(ValueError, "SH label"):
            sog.convert(self.bundle, self.out, sh_camera=(1., 0, 0))
        self.bundle.unlink()
        self.clean()
        self.info["count"] = 3  # Same out-of-bounds label is now unused padding.
        self.meta()
        self.assertEqual(sog.convert(self.src, self.out, sh_camera=(1., 0, 0)), 3)

    def test_sh_overflow_or_undefined_direction_discards_partial_output(self):
        self.profile()
        self.info["shN"]["codebook"] = [3.e38] * 256
        self.meta()
        with self.assertRaisesRegex(ValueError, "SH color outside"):
            sog.convert(self.src, self.out, sh_camera=(0., 0., -1.))
        self.clean()
        table = self.profile(count=2)
        table[0, 5, 1] = 32
        self.layer("centroids", table)
        self.info["count"] = 65537
        self.info["means"]["maxs"] = [1., 0., 0.]
        self.meta()
        pixels = np.zeros((257, 256, 4), "u1")
        pixels[:, :, 3] = 252
        for name in ("high", "s"):
            self.layer(name, pixels)
        self.layer("q", np.full_like(pixels, [128, 128, 128, 252]))
        pixels[256, 0, 0] = 1
        self.layer("labels", pixels)
        pixels[:, :, :3] = 32
        self.layer("c", pixels)
        pixels[:, :, 0] = 1
        pixels[256, 0, 0] = 0
        self.layer("low", pixels)
        with self.assertRaisesRegex(ValueError, "coincides with splat 65536"):
            sog.convert(self.src, self.out, sh_camera=(0., 0., 0.))
        self.clean()
        pixels[256, 0, 0] = 1
        self.layer("low", pixels)
        sog.convert(self.src, self.out, sh_camera=(0., 0., 0.))
        np.testing.assert_allclose(self.read_rows()[-2:, 4], [0., -.5*math.sqrt(3)], atol=1e-7)

    def test_require_known_patched_webp_before_open(self):
        for version in (None, "unknown", "1.3.0", "1.3.1", "1.3.2-rc1"):
            with self.subTest(version=version), patch.object(sog.features, "version", return_value=version), \
                    patch.object(sog.Image, "open") as opened:
                with self.assertRaisesRegex(ValueError, "libwebp 1.3.2"):
                    sog.convert(self.src, self.out)
                opened.assert_not_called()
                self.clean()
        for version in ("1.3.2", "1.3.10", "1.5.0"):
            with patch.object(sog.features, "version", return_value=version):
                sog.check_webp()

    def test_validate_decoder_for_each_layer(self):
        with patch.object(sog.features, "version", side_effect=["1.3.2", None]):
            with self.assertRaisesRegex(ValueError, "libwebp"):
                sog.convert(self.src, self.out)
            self.clean()

    def test_model_policy(self):
        self.info["model"] = "2dgs"
        self.meta()
        with self.assertRaisesRegex(ValueError, "2dgs"):
            sog.convert(self.src, self.out)
        self.clean()
        self.info["model"] = "antialiased"
        self.meta()
        with self.assertWarnsRegex(UserWarning, "antialiased"):
            self.assertEqual(4, sog.convert(self.src, self.out))

    def test_separate_limit_allows_square_padded_layers(self):
        self.info["count"] = 700000
        self.meta()
        pixels = np.full((1024, 1024, 4), [128, 128, 128, 252], dtype="u1")
        self.layer("low", pixels)
        data = (self.src / "low.webp").read_bytes()
        for layer in ("high", "s", "c", "q"):
            (self.src / (layer + ".webp")).write_bytes(data)
        with self.assertRaisesRegex(ValueError, "texels"):
            sog.convert(self.src, self.out, max_texels=1024**2-1)
        self.clean()
        self.assertEqual(700000, sog.convert(self.src, self.out, max_splats=700000))

    def test_sh_palette_layout_and_16bit_labels(self):
        self.info["count"] = 3  # Last texel is unused padding.
        self.info["shN"] = {"bands": 2, "count": 257, "codebook": [0] * 256,
                            "files": ["centroids.webp", "labels.webp"]}
        self.meta()
        self.layer("labels", [[0, 0, 0]] * 4)
        for width, height in [(511, 6), (513, 6), (512, 4)]:
            with self.subTest(width=width, height=height):
                self.layer("centroids", np.zeros((height, width, 3), "u1"))
                with self.assertRaisesRegex(ValueError, "dimensions"):
                    sog.convert(self.src, self.out)
                self.clean()
        self.layer("centroids", np.zeros((6, 512, 3), "u1"))
        self.layer("labels", [[0, 0, 0], [1, 1, 0], [0, 0, 0], [0, 0, 0]])
        with self.assertRaisesRegex(ValueError, "SH label"):
            sog.convert(self.src, self.out)
        self.clean()
        self.layer("labels", [[0, 1, 0], [255, 0, 0], [0, 0, 0], [255, 255, 0]])
        with self.assertWarnsRegex(UserWarning, "higher-order"):
            self.assertEqual(3, sog.convert(self.src, self.out))

    def test_bad_metadata(self):
        for key, value in [("count", True), ("count", -2), ("count", 0), ("count", 9_400_001),
                           ("version", 1), ("version", 3), ("shN", {}), ("quats", None)]:
            with self.subTest(key=key, value=value):
                self.manifest.write_text(json.dumps({**self.info, key: value}))
                with self.assertRaises(ValueError):
                    sog.convert(self.src, self.out)
                self.clean()

    def test_unrepresentable_numbers(self):
        for key, prop, values in [
                ("means", "mins", [4., 1., 0.]), ("means", "maxs", [900., 2., 1.]),
                ("scales", "codebook", [float("inf")] * 256), ("sh0", "codebook", [1] * 255),
                ("scales", "codebook", [-400.] * 256), ("sh0", "codebook", ["1"] * 256)]:
            with self.subTest(key=key, prop=prop):
                bad = {**self.info, key: {**self.info[key], prop: values}}
                self.manifest.write_text(json.dumps(bad))
                with self.assertRaises(ValueError):
                    sog.convert(self.src, self.out)
                self.clean()

    def test_unsafe_layer_names(self):
        for bad in ["../c.webp", r"..\c.webp", "/a.webp", "file:c.webp", "NUL.webp", "https://example.com/a.webp"]:
            with self.subTest(name=bad):
                self.info["sh0"]["files"] = [bad]
                self.meta()
                with self.assertRaisesRegex(ValueError, "filename"):
                    sog.convert(self.src, self.out)
                self.clean()

    def test_zip_entry_rejections(self):
        for key in ["../out.webp", "META.JSON", "symlink.webp"]:
            with self.subTest(key=key):
                self.archive()
                with ZipFile(self.bundle, "a") as z:
                    info = ZipInfo(key)
                    if key == "symlink.webp":
                        info.external_attr = (stat.S_IFLNK | 0o777) << 16
                    z.writestr(info, "target")
                with self.assertRaises(ValueError):
                    sog.convert(self.bundle, self.out)
                self.clean()

    def test_invalid_quaternion_never_publishes(self):
        for bad in [[128, 129, 127, 251], [0, 0, 0, 252]]:
            self.layer("q", [[128, 128, 128, 252]] * 3 + [bad])
            with self.assertRaisesRegex(ValueError, "quaternion at splat 3"):
                sog.convert(self.src, self.out)
            self.clean()

    def test_truncated_quaternion_near_tie_is_valid(self):
        # A writer rounding down 8-bit components can place an encoded tie just
        # beyond the tolerance for nearest rounding. The missing term stays real.
        self.layer("q", [[11, 73, 73, 252]] * 4)
        self.assertEqual(4, sog.convert(self.src, self.out))

    def test_bad_second_batch_discards_completed_first_batch(self):
        self.info["count"] = 65537
        self.meta()
        pixels = np.full((257, 256, 4), 128, np.uint8)
        for layer in ("low", "high", "s", "c"):
            self.layer(layer, pixels)
        pixels[:, :, 3] = 252
        pixels[256, 0, 3] = 230
        self.layer("q", pixels)
        with self.assertRaisesRegex(ValueError, "quaternion at splat 65536"):
            sog.convert(self.src, self.out)
        self.clean()

    def test_duplicate_manifest_keys(self):
        self.manifest.write_text('{"count":4,' + json.dumps(self.info)[1:])
        with self.assertRaisesRegex(ValueError, "Duplicate manifest key"):
            sog.convert(self.src, self.out)
        self.clean()

    def test_bad_texture(self):
        for width, lossless in [(3, True), (5, True), (4, False)]:
            self.layer("s", [[10, 20, 30]] * width, lossless=lossless)
            with self.assertRaises(ValueError):
                sog.convert(self.src, self.out)
            self.clean()
        (self.src / "s.webp").write_bytes(b"RIFF")
        with self.assertRaises(ValueError):
            sog.convert(self.src, self.out)
        self.clean()

    def test_never_overwrite_existing_or_concurrent_output(self):
        self.out.write_bytes(b"prior")
        with self.assertRaises(FileExistsError):
            sog.convert(self.src, self.out)
        self.assertEqual(b"prior", self.out.read_bytes())
        self.out.unlink()
        original = sog.write_rows

        def intervene(*args):
            original(*args)
            self.out.write_bytes(b"new")

        with patch.object(sog, "write_rows", intervene), self.assertRaises(FileExistsError):
            sog.convert(self.src, self.out)
        self.assertEqual(b"new", self.out.read_bytes())
        self.assertFalse(list(self.root.glob("*.part")))

    def test_credit_cannot_inject_header(self):
        with self.assertRaises(ValueError):
            sog.convert(self.src, self.out, credits=["source\nend_header"])
        self.clean()

    def test_cli_rejects_bad_zip_and_reports_error(self):
        self.bundle.write_bytes(b"invalid")
        with redirect_stderr(io.StringIO()) as err:
            self.assertEqual(1, sog.main([str(self.bundle), str(self.out)]))
        self.assertIn("Conversion failed", err.getvalue())
        self.clean()


if __name__ == "__main__":
    unittest.main()
