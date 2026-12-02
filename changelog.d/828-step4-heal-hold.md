---
version: 1.2.3
section: Bosses
---
- **Raid healers stop piling heals on a tank who is already being healed** (#828 step 4). In a gamebot raid or an epic fight, a healer about to cast a big or efficient heal on a tank (including a group heal it turns into a single heal for a raider in another party) at half health or more now waits when another healer's heal is already landing on him and brings him to 80%. It heals the most hurt other raider under 80% instead, or saves its power that turn. A tank under half health still gets every heal. Less overhealing saves the healers' power, and a little of their healing threat. Instant heals, heals over time, group heals, cures and resurrection are unchanged, and so are raiders a boss mechanic has thrown, jailed or marked. Only gamebot raids change: companions, a player's own group and players heal as before. No boss and no heal amount changed. The raid's power row `RAID_HEALER_POWER` also counts these held heals (`tankHeld=`).
