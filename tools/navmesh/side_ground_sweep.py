#!/usr/bin/env python3
"""Side-ground rim sweep (#923, after #845/#911): which non-main walkable areas of a region's seam network are side
ground a bot may be stranded on, and what (if anything) puts a bot there on a fresh world. Read-only.

Runs where a navmesh set is unpacked (navmesh_set.py fetch; the navmesh job's navmesh-ci/set), on its own files:

  python3 tools/navmesh/side_ground_sweep.py --set navmesh-ci/set [--region 200] [--code source/server/GameServer] \
      [--out report.json]

`--set` holds navmesh/seams.json, navmesh/roads.json, navmesh/zoneNNN.nav and world/opendaoc.sqlite3.db (the set's clean
world). Zone extents come from that world's Zones table.

For every walkable area of the region that the seam file lists on a crossing and that is not its zone's main ground:
- its network: the areas joined to it by listed crossings without passing a zone's main ground, and that network's
  crossings to main ground (zone, area, count, and the crossings' extent);
- its own links to main ground (an area with many is ordinary approach ground, not a trap);
- world rows standing on it (navcomp.py on the zone mesh, as seamgraph.py and #845's audit read them): Mob (camps are
  built from these), ZonePoint source and target, BindPoint, Teleport, PathPoints;
- coordinate triples in the game code and data on it (--code; each a lead to read, not a verdict);
- its road anchors and the witness: the anchor nearest the anchors' middle (AutonomousZoneSideGround names one road
  anchor per entry; AutonomousZoneRoads.AreaAt reads an anchor as its own area);
- its listed crossings per border: the first, middle and last (the samples UT_SideGround845.EveryListedAreaGetsAWayOff
  tests on every listed area).

The verdict "side" needs: not main ground, no world row and no code post on it, a witness, and no more than
--max-main-links listed crossings (from that area's side) straight to main ground. Code posts:
AutonomousZoneSideGround.cs itself (the list and its witnesses) is skipped, and the known posts in KNOWN_POSTS (repairs
and avoidance of this ground, not destinations) are reported as notes that don't change the verdict. The trips check
(no main-ground itinerary step onto it) is the navmesh job's (UT_SideGround923.MainGroundAndApproachTripsNeverStepOntoSideGround)
and seam_route_sim.py's.
"""
import argparse, json, math, os, re, sqlite3, sys
from collections import Counter, defaultdict

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, '..', '..', 'source', 'server', 'tools', 'navmesh_splice'))


def load(set_dir, region):
    seams = json.load(open(os.path.join(set_dir, 'navmesh', 'seams.json')))
    roads = json.load(open(os.path.join(set_dir, 'navmesh', 'roads.json')))
    main = {int(z): a for z, a in seams['main'].get(str(region), {}).items()}
    borders = seams['regions'].get(str(region), [])
    return seams, roads, main, borders


def graph(borders, main):
    """Area nodes (zone, area) joined by listed crossings; each crossing kept with its border and position."""
    adj = defaultdict(Counter)
    crossings = defaultdict(list)   # (zone, area) -> [(other zone, other area, vertical, border, along, z)]
    for b in borders:
        f, t = b['from'], b['to']
        for along, zf, zt, af, at in b['points']:
            if af < 0 or at < 0:
                continue
            adj[(f, af)][(t, at)] += 1
            crossings[(f, af)].append((t, at, b['vertical'], b['border'], along, zf))
    return adj, crossings


def is_main(main, node):
    return main.get(node[0]) == node[1]


def networks(adj, main):
    seen, out = set(), []
    for node in sorted(adj):
        if node in seen or is_main(main, node):
            continue
        comp, stack = set(), [node]
        while stack:
            n = stack.pop()
            if n in comp or is_main(main, n):
                continue
            comp.add(n)
            stack += [m for m in adj[n] if not is_main(main, m)]
        seen |= comp
        out.append(comp)
    return out


def zones_of(db, region):
    con = sqlite3.connect(f'file:{db}?mode=ro', uri=True)
    rows = con.execute('select ZoneID, OffsetX, OffsetY, Width, Height from Zones where RegionID=?', (region,)).fetchall()
    return {z: (ox * 8192, oy * 8192, w * 8192, h * 8192) for z, ox, oy, w, h in rows}


def zone_at(zones, x, y):
    for z, (zx, zy, w, h) in zones.items():
        if zx <= x < zx + w and zy <= y < zy + h:
            return z
    return None


def world_points(db, region):
    con = sqlite3.connect(f'file:{db}?mode=ro', uri=True)
    tables = {r[0].lower(): r[0] for r in con.execute("select name from sqlite_master where type='table'")}
    out = []
    def q(kind, sql):
        try:
            for row in con.execute(sql, (region,)):
                out.append((kind, row[0], float(row[1]), float(row[2]), float(row[3])))
        except sqlite3.Error as e:
            print(f'  ({kind}: {e})', file=sys.stderr)
    q('Mob', f"select Name, X, Y, Z from {tables['mob']} where Region=?")
    q('ZonePoint source', f"select Id, SourceX, SourceY, SourceZ from {tables['zonepoint']} where SourceRegion=? and SourceX>0")
    q('ZonePoint target', f"select Id, TargetX, TargetY, TargetZ from {tables['zonepoint']} where TargetRegion=?")
    q('BindPoint', f"select Region, X, Y, Z from {tables['bindpoint']} where Region=?")
    if 'teleport' in tables:
        q('Teleport', f"select TeleportID, X, Y, Z from {tables['teleport']} where RegionID=?")
    if 'path' in tables and 'pathpoints' in tables:
        q('PathPoints', f"select p.PathID, p.X, p.Y, p.Z from {tables['pathpoints']} p join {tables['path']} h on "
                        f"h.PathID=p.PathID where h.RegionID=?")
    return out


# Code posts that are not destinations: (file path suffix, reason). Reported as notes; they don't change the verdict.
KNOWN_POSTS = [
    ('bots/autonomous/AutonomousRouteHotspotRepair.cs', "#845: the September edge-167 source repair (no longer resolves, #838)"),
    ('bots/autonomous/AutonomousZoneItinerary.cs', "#845: TryNextStepCore's 201/202>203 staging, which keeps trips off the Connacht rim"),
]
SKIPPED_FILES = ('AutonomousZoneSideGround.cs',)   # the list itself: each entry's witness stands on its own area

TRIPLE = re.compile(r'(?<![\d.])(\d{5,6})(?:\.\d+)?f?\s*,\s*(\d{5,6})(?:\.\d+)?f?\s*,\s*(-?\d{2,5})(?:\.\d+)?f?(?![\d.])')
# Keyed JSON objects ({"x": 1, "y": 2, "z": 3}) and C# assignments (X = 1; Y = 2; Z = 3 or X = 1, Y = 2, Z = 3).
KEYED = re.compile(r'"x"\s*:\s*(-?\d{5,6})(?:\.\d+)?\s*,\s*"y"\s*:\s*(-?\d{5,6})(?:\.\d+)?\s*,\s*"z"\s*:\s*(-?\d{2,5})', re.I)
ASSIGNED = re.compile(r'\bX\s*=\s*(\d{5,6})(?:\.\d+)?f?\s*[;,]\s*Y\s*=\s*(\d{5,6})(?:\.\d+)?f?\s*[;,]\s*Z\s*=\s*(-?\d{2,5})')


def code_points(root):
    for dirpath, _, files in os.walk(root):
        for name in files:
            if not name.endswith(('.cs', '.json')) or name in SKIPPED_FILES:
                continue
            path = os.path.join(dirpath, name)
            try:
                text = open(path, encoding='utf-8', errors='replace').read()
            except OSError:
                continue
            for pattern in (TRIPLE, KEYED, ASSIGNED):
                for m in pattern.finditer(text):
                    line = text.count('\n', 0, m.start()) + 1
                    yield f'{os.path.relpath(path, root)}:{line}', float(m.group(1)), float(m.group(2)), float(m.group(3))


def known_post(where):
    for suffix, why in KNOWN_POSTS:
        if where.split(':')[0].replace(os.sep, '/').endswith(suffix):
            return why
    return None


class Meshes:
    def __init__(self, nav_dir):
        self.dir, self.cache = nav_dir, {}

    def get(self, zone):
        if zone not in self.cache:
            from navcomp import NavAreas
            path = os.path.join(self.dir, f'zone{zone:03d}.nav')
            self.cache[zone] = NavAreas(path) if os.path.exists(path) else None
        return self.cache[zone]

    def area(self, zone, x, y, z, tolerance=256):
        m = self.get(zone)
        if m is None:
            return None
        i = m.locate(x, y, z, tolerance=tolerance)
        return None if i is None else m.root[i]


def witness(anchors):
    if not anchors:
        return None
    mx = sorted(a[0] for a in anchors)[len(anchors) // 2]
    my = sorted(a[1] for a in anchors)[len(anchors) // 2]
    return min(anchors, key=lambda a: ((a[0] - mx) ** 2 + (a[1] - my) ** 2, a[0], a[1], a[2]))


def samples(crossing_list):
    by_border = defaultdict(list)
    for t, at, vertical, border, along, z in crossing_list:
        by_border[(t, at, vertical, border)].append((along, z))
    out = []
    for (t, at, vertical, border), pts in sorted(by_border.items()):
        pts.sort()
        picks = sorted({0, len(pts) // 2, len(pts) - 1})
        for i in picks:
            along, z = pts[i]
            x, y = (border, along) if vertical else (along, border)
            out.append(dict(to_zone=t, to_area=at, x=x, y=y, z=z, of=len(pts)))
    return out


def sweep(set_dir, region, code_root, max_main_links):
    seams, roads, main, borders = load(set_dir, region)
    adj, crossings = graph(borders, main)
    db = os.path.join(set_dir, 'world', 'opendaoc.sqlite3.db')
    zones = zones_of(db, region)
    meshes = Meshes(os.path.join(set_dir, 'navmesh'))
    candidates = sorted(n for n in adj if not is_main(main, n))
    cand = set(candidates)

    hits, notes = defaultdict(list), defaultdict(list)
    for kind, key, x, y, z in world_points(db, region):
        zone = zone_at(zones, x, y)
        if zone is None:
            continue
        a = meshes.area(zone, x, y, z)
        if (zone, a) in cand:
            hits[(zone, a)].append(dict(kind=kind, key=str(key), x=x, y=y, z=z))
    if code_root:
        for where, x, y, z in code_points(code_root):
            zone = zone_at(zones, x, y)
            if zone is None:
                continue
            a = meshes.area(zone, x, y, z, tolerance=160)
            if (zone, a) in cand:
                why = known_post(where)
                (notes if why else hits)[(zone, a)].append(dict(kind='code', key=where, x=x, y=y, z=z, **({'why': why} if why else {})))

    anchors = defaultdict(list)
    for zid, zr in roads['zones'].items():
        for a in zr['anchors']:
            anchors[(int(zid), a[3])].append(a[:3])

    report = dict(region=region, main=main, networks=[], areas=[])
    nets = networks(adj, main)
    for net in sorted(nets, key=lambda c: (-len(c), sorted(c))):
        links = sorted(((u, v, adj[u][v]) for u in net for v in adj[u] if is_main(main, v)), key=lambda l: (l[0], l[1]))
        report['networks'].append(dict(areas=[f'{z}:{a}' for z, a in sorted(net)],
                                       main_links=[dict(side=f'{u[0]}:{u[1]}', main=f'{v[0]}:{v[1]}', crossings=n)
                                                   for u, v, n in links]))
    for node in candidates:
        main_links = sum(n for m, n in adj[node].items() if is_main(main, m))
        w = witness(anchors.get(node, []))
        reasons = []
        if hits.get(node):
            reasons.append(f'{len(hits[node])} world or code points on it')
        if w is None:
            reasons.append('no road anchor (no witness)')
        if main_links > max_main_links:
            reasons.append(f'{main_links} crossings straight to main ground')
        report['areas'].append(dict(
            area=f'{node[0]}:{node[1]}', zone=node[0], id=node[1], crossings=len(crossings[node]),
            neighbours={f'{m[0]}:{m[1]}': n for m, n in sorted(adj[node].items())}, main_links=main_links,
            points=hits.get(node, []), notes=notes.get(node, []), anchors=len(anchors.get(node, [])), witness=w,
            samples=samples(crossings[node]), verdict='side' if not reasons else 'not listed', why=reasons))
    return report


def main():
    ap = argparse.ArgumentParser(description=__doc__.split('\n')[0])
    ap.add_argument('--set', required=True, help='an unpacked navmesh set (navmesh/, world/)')
    ap.add_argument('--region', type=int, default=200)
    ap.add_argument('--code', help='game code and data to scan for coordinate posts (source/server/GameServer)')
    ap.add_argument('--max-main-links', type=int, default=1,
                    help="an area with more listed crossings (from its side) straight to main ground is approach ground, "
                         "not a trap (#845's network links are single crossings)")
    ap.add_argument('--out', help='write the JSON report here')
    a = ap.parse_args()
    report = sweep(a.set, a.region, a.code, a.max_main_links)
    if a.out:
        with open(a.out, 'w') as f:
            json.dump(report, f, indent=1)
    for net in report['networks']:
        print(f"network of {len(net['areas'])}: {' '.join(net['areas'])}")
        for link in net['main_links']:
            print(f"  to main ground: {link['side']} > {link['main']} ({link['crossings']} crossings)")
    for area in report['areas']:
        w = area['witness']
        print(f"{area['area']:>12} {area['verdict']:<11} crossings={area['crossings']:<4} mainLinks={area['main_links']:<3} "
              f"anchors={area['anchors']:<4} witness={'-' if w is None else ','.join(str(round(v)) for v in w)} "
              f"{'; '.join(area['why'])}")
        for p in area['points'][:5]:
            print(f"      {p['kind']} {p['key']} at {p['x']:.0f},{p['y']:.0f},{p['z']:.0f}")
        for p in area['notes']:
            print(f"      note: {p['key']} at {p['x']:.0f},{p['y']:.0f},{p['z']:.0f} ({p['why']})")


if __name__ == '__main__':
    main()
