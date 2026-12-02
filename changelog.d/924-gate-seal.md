---
version: 1.2.3
section: RvR
---
- **Shut keep gates hold** (#924, step 2; owner decision 130A: sealed in server code, no navmesh change). A shut keep door
  now blocks its whole opening for every NPC path: at start-up each keep door also takes the door polygons across its
  gate's width, not only those beside its centre, and a shut door the navmesh has no polygons for (35 at start-up, the
  relic gates among them) stops any walk that crosses it, as a registered gate does. The outer gates of Caer Berkstead and
  Caer Caledon, whose openings the navmesh leaves walkable beside the gate, get the same rule (owner decision Q131 A). Gamebots planning a keep attack also
  treat a shut enemy postern without polygons as shut. The server settings `keep_gate_seal` (on) and `keep_gate_seal_off`
  (KeepIDs or door ids to leave out) switch it per keep; the door polygons change at the next start. **Tests only.**
