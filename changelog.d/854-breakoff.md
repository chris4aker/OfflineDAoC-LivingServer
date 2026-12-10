---
version: 1.3
section: RvR
---
- **Defenders break off to a thinly held keep once its attackers march** (#854). A warband defending one keep now answers
  another keep of its realm that is under siege and holds less than half its defenders, as soon as that siege's army has
  marched (or its battle has begun), not only after its fight has started. Before, a keep nobody had reached never counted
  as started, so no one was allowed to help it. A keep whose army is still gathering at its border keep is not helped, a
  keep that holds a relic still sends no one, and a defence answering a player's attack is left alone. The thresholds are
  unchanged. `RVR_DEFENSE_BREAKOFF_DECLINED` names `target-not-marching` where it said `target-not-started`, and gains
  `targetMarching=yes|no`. Tests only.
