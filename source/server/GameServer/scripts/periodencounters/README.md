# Period encounters (Prima)

The Prima scripted encounters: Cuinn,
Talvor, the Emmisary of Logi, Brungar, Zargin, the panicked syhr'phint, the ixthiar creeper, Celain Eirich, the
Unseelie Envoy convoy, the anglator lures, the scourgin, the Star Lake procession, Arr, Thergus's ogre war, Gormror's
raid and Hamorik's ritual. The files are kept as they were written.

Nothing here runs on its own. An encounter starts only on a world row that names its class or brain (a Mob row's
`ClassType` or `Brain`), and a Living Server package never changes world rows. Those rows reach a world through a
world update made with `source/tools/true165_prima_content.py`; see `docs/TRUE165-CONTENT.md`.
