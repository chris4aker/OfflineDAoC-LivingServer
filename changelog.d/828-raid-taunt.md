---
version: 1.2.3
section: Bosses
---
- **Raid tanks hold the boss for the whole raid** (#828 step 2; owner 128A). In a gamebot raid every raid boss now gets a main tank and an off-tank from the raid's tanks, and both fight him. When he turns to a healer or anyone else who isn't a tank, the nearest raid tank taunts him back, whatever party it is in. Before, a tank only taunted for its own party. The main tank also takes him back from another tank, and the off-tank takes over when the main tank falls. Bosses with their own taunt plan keep it (Legion, Lord Gildas, the Soul Reckoner, King Tuscar and Queen Kula, and the catalog's taunt bosses). Only gamebot raids change: companions, a player's own group and players are never moved. No boss changed. `EPIC_TACTIC_TAUNT` gains `rule=` (`boss`, `raid-main`, `raid-off`, `raid-near`).
