"""Tests for tools/navmesh/side_ground_sweep.py (#923) on a synthetic seam file: networks, main-ground links, the witness,
the code-post scan (skipped list file, known posts as notes, keyed JSON and C# assignment forms).

    python3 -m unittest discover -s tools/navmesh/tests -v
"""
import os
import sys
import tempfile
import unittest

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), '..'))
import side_ground_sweep as sweep  # noqa: E402

MAIN = {1: 10, 2: 20, 3: 30}
BORDERS = [
    # zone 1 area 11 (side) <-> zone 2 area 21 (side): a rim pair
    {'from': 1, 'to': 2, 'vertical': True, 'border': 1000, 'points': [[100, 5, 5, 11, 21], [164, 5, 5, 11, 21], [228, 5, 5, 11, 21]]},
    # zone 2 area 21 > zone 3 main 30: one single crossing to main ground
    {'from': 2, 'to': 3, 'vertical': False, 'border': 2000, 'points': [[500, 5, 5, 21, 30]]},
    # zone 1 main 10 <-> zone 2 main 20
    {'from': 1, 'to': 2, 'vertical': True, 'border': 1000, 'points': [[900, 5, 5, 10, 20], [964, 5, 5, 10, 20]]},
    # zone 3 area 31 (side) > main 20, many crossings: approach ground
    {'from': 3, 'to': 2, 'vertical': False, 'border': 2000, 'points': [[a, 5, 5, 31, 20] for a in range(0, 640, 64)]},
    # a no-floor sample is ignored
    {'from': 3, 'to': 1, 'vertical': True, 'border': 3000, 'points': [[10, 5, 5, -1, 11]]},
]


class Sweep(unittest.TestCase):
    def setUp(self):
        self.adj, self.crossings = sweep.graph(BORDERS, MAIN)

    def test_networks_stop_at_main_ground(self):
        nets = sorted(sorted(n) for n in sweep.networks(self.adj, MAIN))
        self.assertEqual(nets, [[(1, 11), (2, 21)], [(3, 31)]])

    def test_main_links_and_samples(self):
        self.assertEqual(sum(n for m, n in self.adj[(2, 21)].items() if sweep.is_main(MAIN, m)), 1)
        self.assertEqual(sum(n for m, n in self.adj[(3, 31)].items() if sweep.is_main(MAIN, m)), 10)
        samples = sweep.samples(self.crossings[(1, 11)])
        self.assertEqual([s['y'] for s in samples], [100, 164, 228])   # first, middle, last of one border
        self.assertTrue(all(s['x'] == 1000 for s in samples))

    def test_witness_is_the_anchor_nearest_the_middle(self):
        anchors = [[0, 0, 1], [100, 90, 2], [40, 40, 3], [200, 0, 4], [110, 60, 5]]   # middle: 100, 40
        self.assertEqual(sweep.witness(anchors), [110, 60, 5])
        self.assertIsNone(sweep.witness([]))

    def test_code_scan_forms_skip_and_known_posts(self):
        with tempfile.TemporaryDirectory() as root:
            os.makedirs(os.path.join(root, 'bots', 'autonomous'))
            def write(name, text):
                with open(os.path.join(root, 'bots', 'autonomous', name), 'w') as f:
                    f.write(text)
            write('A.cs', 'new Vector3(330501, 483419, 7480);\nvar p = new Point { X = 312345, Y = 456789, Z = 1234 };\n')
            write('b.json', '{"x": 321000, "y": 654000, "z": 4321}')
            write('AutonomousZoneSideGround.cs', 'new(319949, 483614, 11303)')
            write('AutonomousRouteHotspotRepair.cs', 'new(330501, 483419, 7480)')
            got = {(w.split(':')[0].replace(os.sep, '/'), x, y, z) for w, x, y, z in sweep.code_points(root)}
        self.assertIn(('bots/autonomous/A.cs', 330501, 483419, 7480), got)
        self.assertIn(('bots/autonomous/A.cs', 312345, 456789, 1234), got)
        self.assertIn(('bots/autonomous/b.json', 321000, 654000, 4321), got)
        self.assertFalse(any(w.endswith('AutonomousZoneSideGround.cs') for w, *_ in got), 'the list itself is skipped')
        self.assertIsNotNone(sweep.known_post('bots/autonomous/AutonomousRouteHotspotRepair.cs:86'))
        self.assertIsNone(sweep.known_post('bots/autonomous/A.cs:1'))


if __name__ == '__main__':
    unittest.main()
