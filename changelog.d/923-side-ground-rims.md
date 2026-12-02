---
version: 1.2.3
section: Fixes
---
- **More Hibernian rims bots step down from** (#923; owner decision 129A; `UT_SideGround923`, `UT_SideGround845`,
  `UT_SideGroundRule845`). **Tests only.** The side-ground escape of #845 now knows every high rim of region 200's rim
  networks, not only the eight around Lough Derg and Sheeroe: 20 more areas along the Lough Derg, Shannon Estuary, Cliffs
  of Moher, Lough Gur, Bog of Cullen, Valley of Bri Leith, Connacht, Cursed Forest, Mount Collory, Cruachan Gorge,
  Breifine and Emain Macha borders. A Hibernian gamebot that ends up on one steps down to the nearest open ground of its
  zone the first time a route fails, instead of failing three routes and going back to Tir na Nog. Players and companion
  bots are unchanged. Nothing on a fresh world puts a bot there (`tools/navmesh/side_ground_sweep.py`, a new read-only
  sweep over a navmesh set). No navmesh or route-data file changes.
