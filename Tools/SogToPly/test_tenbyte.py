"""Compact source encoder tests. All fixtures are local and synthetic."""
import binascii
from contextlib import redirect_stderr
import hashlib
import io
import json
import os
import struct
import unittest
from unittest.mock import patch

import numpy as np

import tenbyte
from _tenbyte_ans import frequencies
import test_sog_to_ply as fixtures


class CompactTests(unittest.TestCase):
    def setUp(self):
        self.f = fixtures.ConversionTests()
        self.f.setUp()
        self.addCleanup(self.f.doCleanups)
        self.dc = self.f.root / 'out.tb29'
        self.sh = self.f.root / 'out.tbsh'

    def header(self, data):
        magic, size, total, crc = struct.unpack_from('<8sIII', data)
        self.assertEqual(magic, b'TB29\x01\0\0\0')
        self.assertEqual(total, len(data) - 20)
        self.assertEqual(crc, binascii.crc32(data[20:]))
        self.assertTrue(0 < size <= 16384)
        return json.loads(data[20:20+size])

    def clean(self):
        self.assertFalse(self.sh.exists())
        self.assertFalse(self.dc.exists())
        self.assertFalse(list(self.f.root.glob('*.part')))

    def test_archive_folder_and_manifest_retain_attribution_and_order(self):
        note = 'Author — Source\nLicense\nRequired extra line'
        (self.f.src / 'ATTRIBUTION.txt').write_text(note, encoding='utf-8', newline='\n')
        self.f.info['scales']['codebook'].reverse()
        self.f.meta()
        self.f.archive()
        scan, _ = tenbyte._read(self.f.src, False, ())
        original = np.asarray(self.f.info['scales']['codebook'])[[0,64,128]]
        np.testing.assert_array_equal(scan.books['scale'][scan.indices['scale'][0]], original)
        np.testing.assert_array_equal(scan.books['alpha'][scan.indices['alpha'][:,0]], [1,128,255,0])
        np.testing.assert_array_equal(scan.omitted, np.arange(4))
        outputs = []
        for src in (self.f.src, self.f.manifest, self.f.bundle):
            self.assertEqual(4, tenbyte.convert(src, self.dc, credits=['Extra']))
            outputs.append(self.dc.read_bytes())
            self.dc.unlink()
        self.assertEqual(outputs[0], outputs[1])
        self.assertEqual(outputs[0], outputs[2])
        meta = self.header(outputs[0])
        self.assertEqual(meta['count'], 4)
        self.assertEqual(meta['attribution'], note+'\nExtra')
        self.assertEqual(meta['source_manifest'], hashlib.sha256(self.f.manifest.read_bytes()).hexdigest())
        self.assertEqual(meta['name'], 'scan')
        self.clean()

    def test_sh_bands_term_order_padding_and_sparse_labels(self):
        for degree in (1, 2, 3):
            width = (degree+1)**2 - 1
            table = self.f.profile(degree, 257, [256,0,256,1])
            row = np.arange(3*width).reshape(width,3)
            table.reshape(-1,width,3)[256] = row
            self.f.layer('centroids', table)
            self.assertEqual(4, tenbyte.convert(self.f.src,self.sh))
            data = self.sh.read_bytes()
            magic, base, bits, size, n, crc = struct.unpack_from('<8sIIIII', data)
            self.assertEqual((magic,bits,size,n), (b'TBSH29\x01\0',8,23040,4))
            self.assertEqual(crc, binascii.crc32(data[28:]))
            self.assertEqual(len(data), 28+base+size+4)
            self.assertEqual(self.header(data[28:28+base])['count'], n)
            book = np.frombuffer(data,'<f2',256*45,offset=28+base).reshape(256,15,3)
            np.testing.assert_array_equal(book[2,:width],row/64.)
            self.assertFalse(book[:,width:].any())
            self.assertEqual(data[-4:], bytes([2,0,2,1]))
            self.sh.unlink()

    def test_rejects_malformed_input_and_impossible_budgets(self):
        for limit in (0,-1,True,128*1024*1024+1,1024):
            with self.assertRaisesRegex(ValueError,'max-bytes'):
                tenbyte.convert(self.f.src,self.dc,max_bytes=limit)
        with self.assertRaisesRegex(ValueError,'shN'):
            tenbyte.convert(self.f.src,self.sh)
        with self.assertRaisesRegex(ValueError,'16 KiB'):
            tenbyte.convert(self.f.src,self.dc,credits=['x'*16384])
        self.f.layer('q', [[0,0,0,252]]*4)
        with self.assertRaisesRegex(ValueError,'quaternion'):
            tenbyte.convert(self.f.src,self.dc)
        self.f.info['count'] = 9400001
        self.f.meta()
        with self.assertRaisesRegex(ValueError,'9400000'):
            tenbyte.convert(self.f.src,self.dc)
        self.f.manifest.write_bytes(b'{"version":2,"version":2}')
        with self.assertRaisesRegex(ValueError,'Duplicate'):
            tenbyte.convert(self.f.src,self.dc)
        self.clean()

    def test_invalid_coefficient_and_position_bounds(self):
        self.f.profile()
        self.f.info['shN']['codebook'][0] = 128
        self.f.meta()
        with self.assertRaisesRegex(ValueError,'SH coefficients'):
            tenbyte.convert(self.f.src,self.sh)
        self.f.info['means']['maxs'][0] = 41
        self.f.meta()
        with self.assertRaisesRegex(ValueError,'position bounds'):
            tenbyte.convert(self.f.src,self.sh)
        self.clean()

    def test_cli_failure_and_existing_destination(self):
        errors = io.StringIO()
        with redirect_stderr(errors):
            self.assertEqual(1,tenbyte.main([str(self.f.src),str(self.sh)]))
        self.assertIn('shN',errors.getvalue())
        self.clean()
        self.dc.write_bytes(b'keep')
        with self.assertRaises(FileExistsError):
            tenbyte.convert(self.f.src,self.dc)
        self.assertEqual(self.dc.read_bytes(),b'keep')

    def test_racing_destination_is_preserved(self):
        def reserve(temp, target):
            self.dc.write_bytes(b'keep')
            raise FileExistsError('concurrent writer')
        with patch.object(os, 'rename' if os.name == 'nt' else 'link', reserve):
            with self.assertRaises(FileExistsError):
                tenbyte.convert(self.f.src,self.dc)
        self.assertEqual(self.dc.read_bytes(),b'keep')
        self.assertFalse(list(self.f.root.glob('*.part')))

    def test_entropy_tables_handle_extreme_skew_and_empty_contexts(self):
        h = np.zeros((3,256),dtype='i8')
        h[0,:] = 1
        h[1,:] = np.arange(1,257)
        h[1,2] = 9400000
        f = frequencies(h)
        self.assertTrue((f[h > 0] > 0).all())
        self.assertTrue((f.sum(1) == 4096).all())


if __name__ == '__main__':
    unittest.main()
