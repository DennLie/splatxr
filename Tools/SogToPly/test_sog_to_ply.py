"""Local synthetic SOG v2 fixtures. No downloaded data or network access."""
from contextlib import redirect_stderr
import io
import json
from pathlib import Path
import stat
import tempfile
import unittest
from unittest.mock import patch
from zipfile import ZipFile, ZipInfo, ZIP_DEFLATED

import numpy as np
from PIL import Image

import sog_to_ply as sog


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
