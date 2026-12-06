---
version: 1.2.3
section: RvR
---
- **Battleground keep storms clear the gate again** (#855). The storm on a battleground's central keep counted the keep's hastener, who can't be attacked, as one of the gate's guards. The gate could never be cleared, and the storm often walked past the live gate guards to "fight" the hastener. Now gate clears, rally points and the tower's foot only count guards that can be fought. A stormer whose gate guard stands above or below it walks up to the guard instead of standing still. The keep's guards and lord are unchanged. BG_RALLY_REGROUP also logs `upPeak=`, the most stormers up the lord's tower at once.
