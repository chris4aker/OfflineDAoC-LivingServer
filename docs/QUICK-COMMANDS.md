# DAoC - Living Server quick commands

These are the everyday commands, not the exhaustive list of every
inherited game/server command. They are registered for normal players in this
release; some still have level, target, party or state requirements.

## Launcher bot generation

Click **+ Lv.1**, **+ Lv.20** or **+ Lv.50** under a faction to create bots for that faction.
**+ Lv.20** makes bots at a random level from 20 to 24, the Thidranki battleground bracket; they go
there for the **Battlegrounds %** share set for Levels 20–49 on the Bot Goals Setting tab. At their first
login the server gives them plain merchant armour and weapons for their level, free; **+ Lv.1** bots still earn theirs.
Hold **Ctrl** for **+100 bots** per click, or **Shift** for **+10**. Without a
modifier, create one bot. Start small and increase population for your PC's capacity.

## Travel and finding mobs

| Command | What it does |
|---|---|
| `/tele X` | Teleport to a gamebot; replace X with its name. You can also right-click bot names in the launcher to teleport. |
| `/mobs X` | List mob names at a level; replace X with the level number. |
| `/tele mob X` | Teleport to a mob spawn; use the mob's exact name for X. Dungeon targets use the configured entrance approach where applicable. |
| `/tc` | Teleport to your realm's Realm Exchange NPC. |
| `/stables` | List every stablemaster horse route in your realm, one page at a time, including the neutral dragonfly, gryphon and wyvern routes. `/stables X` shows page X. |
| `/stables classic` | Jump to your realm's Classic stable routes. |
| `/stables si` | Jump to your realm's Shrouded Isles stable routes. |

## Helper groups, grinding, and raids

| Command | What it does |
|---|---|
| `/grind` | Start automated grinding with a helper group, including for AFK use. |
| `/pull` | Order your helper group and pets to engage your selected enemy. When possible, a tank makes first contact before the rest of the group joins the fight. |
| `/train <line> <level>` | Train a specialization to the chosen level using your available specialization points. Select a valid trainer for your class first. |
| `/spawn` | Open the menu of valid helpers to summon. |
| `/spawn X` | Summon a helper by class name instead of using the menu; useful for macros. Its build (spec) is random. |
| `/spawn specs` | Open a menu of every class of your realm with its builds, for example Healer (Mending), Healer (Augmentation), Healer (Pacification). Each build is named after the spec line it trains highest. |
| `/spawn X Y` | Summon class X with spec Y, written in full as `/spawn specs` shows it, for example `/spawn healer augmentation`; useful for macros (`/macro aug /spawn healer augmentation`). |
| `/raid 40` | Enable a 40-member helper raid. Use **before** `/spawn`. Requires level 50; the total includes you. |
| `/raid 80` | Enable an 80-member helper raid. Use **before** `/spawn`. Requires level 50; the total includes you. |
| `/aggressive` | Helpers and companions automatically engage what you attack, while retaining defensive reactions. |
| `/defensive` | Helpers and companions stay near you and engage nearby threats, letting you pull mobs back to the group; useful for harder content. |
| `/hold` | Every bot in your group (helpers, companions and gamebots grouped with you) only fights back what attacks it: no new fights, no assisting, no pulls. Healers keep healing. For sneaking past a fight or waiting at a keep. `/aggressive` or `/defensive` ends it. |
| `/order attack`, `/order assist`, `/order hold`, `/order regroup` | Order your group in a fight; a macro works too (`/macro Atk /order attack`), and so does the word alone in `/group`. **attack**: everyone goes for your selected target now. **assist**: they fight only your fight and switch when you switch. **hold**: as `/hold`, until the fight ends. **regroup**: they break off and come back to you, and defend you and the group once back. An order lasts until your next order or the end of the fight; then your stance from before (`/defensive`, `/aggressive`, `/hold`) comes back. `/order` alone lists them. |
| `/order focus` | Your group goes for their healer: the nearest enemy healer (a healer or hybrid healer) your group has noticed within its range of you (2,000, or 1,000 on `/defensive`), in the frontier, battlegrounds, Darkness Falls and the battle dungeons. It works as `/order attack` on that healer, until it falls, your next order or the end of the fight. A healer standing under their guards or in a safe area is never picked. If they see no healer, one of them says so and nothing changes. Also `focus`, `focus healer`, `focus their healer`, `focus the healer`, `kill their healer` or `kill the healer` alone in `/group`. |
| `/order spread`, `/order stack` | Only in the frontier, the battlegrounds, Darkness Falls and the neutral battle dungeons. **spread** (`spread out`, `scatter`): your healers and casters take their attack-formation places behind the front and apart, healers more than 350 apart, even before contact. **stack** (`stack up`, `stack on me`): every bot holds within 150 of you; casters and healers cast from there, fighters only fight what reaches the stack or hits them. Each lasts until your next order or the end of the fight. |
| `/order kite` | Kite back, only in the frontier, the battlegrounds, Darkness Falls and the neutral battle dungeons. Your casters and healers step back from the nearest enemy melee fighter in short legs and fight between them, never more than 1,000 from you; healers heal first while the melee is not yet close. Your melee hold a line in front of them and fight what reaches them or hits them. Until your next order or the end of the fight. Also `kite`, `kite back` or `back off` alone in `/group`. |
| `/order pbaoe` | Select an enemy first. Your PBAoE casters run in on it, wait a moment (3 seconds at most) for each other and bomb together, even when an enemy there is mezzed (that first bomb only); then they keep bombing there as long as nobody there is mezzed. The rest of your group attacks it as `/order attack`. Until it falls, your next order or the end of the fight. If nobody in your group has a PBAoE, one of them says so and nothing changes. Also `pbaoe`, `pbae`, `pbaoe them`, `pbae them`, `bomb` or `bomb them` alone in `/group`. |
| `/order cc` | Select an enemy first. One of your bots holds it with its best hold: a mez, else a stun, else a root, never one the enemy is immune to (the nearest of those with the best hold casts, and tries once more 5 seconds later if the first didn't hold). While it is held, the rest of your group leaves it alone and switches off it. It works best on an enemy your group isn't hitting: a hit breaks a mez. The order ends when the hold wears off or breaks, when it falls, when the caster gives up, at your next order or at the end of the fight. If it is already held, or nobody can hold it, one of them says so and nothing changes. Also `cc`, `cc that`, `cc it`, `cc target`, `cc my target`, `mez`, `mez that`, `mez it`, `mez target` or `mez my target` alone in `/group`. |
| `/order rez` | Everyone in your group who can rez raises your dead now, even in the middle of a fight: dead healers first, then the nearest, one rezzer per body (a body that already has a rez offered is left alone). If an enemy is within 1,500 of you, the one who answers warns you ("They're close, cover us."), and they rez anyway. The order ends when nobody is left to raise, after a minute, or with your next order; the end of the fight doesn't end it. If nobody is dead, or nobody can rez, one of them says so and nothing changes. Also `rez`, `res`, `rezz`, `rez up`, `rez them`, `rez the dead` or `rez everyone` alone in `/group`. |
| `/order sprint` | Your group sprints while it moves and stops sprinting while it stands. It ends with your next order, at the end of the fight (or after 2 minutes with no fight), and for each bot when its endurance runs low (below 10%). For now it speeds up only the gamebots in a group you lead, in RvR; companions keep their usual speed. Also `sprint`, `sprint on`, `sprint now`, `speed` or `run run` alone in `/group`. |
| `/order retreat` | Your group drops the fight and runs to the nearest keep or tower your realm holds in the region that they can walk to, or else your realm's portal keep: they put their pets on follow, sprint and run, and fight back only when they can't get away (rooted, or below half health and being hit). The order ends when they have all arrived, after a minute, or with your next order; the end of the fight doesn't end it. If your realm holds no keep there, one of them says "We hold no keep to fall back to here." and nothing changes. Also `retreat`, `fall back`, `run`, `retreat to the keep`, `back to the keep`, `run to the keep` or `to the keep` alone in `/group`. |
| Order menu | Right-click (or `/interact`) a bot of your group that takes your orders: its window lists every order and call as a link, and a click gives it, as `/order` would. A hired companion's own window has an `[orders]` link to the same menu. Selecting your bot drops your enemy target, so attack, pbaoe and cc aren't links: in a fight use a macro (`/macro Atk /order attack`). |
| `/camp` | Your party bots (helpers, hired and `/bot` companions, and gamebots in a group you lead) hold the spot you stand on. They defend themselves, heal, rest there, and fight what you pull back to them (anything within 700 of the camp, or anything hitting them or a groupmate at the camp). They don't follow you out. `/camp` again moves the camp to where you stand. The camp is a place, not a stance: `/aggressive`, `/defensive` and `/hold` still decide what they fight inside it, `/pull` stays inside it, and `/order attack` or `/order assist` takes them out for that fight, after which they walk back. Also `/order camp`, or `camp` alone in `/group`. The camp ends with `/follow`, `/camp off`, `/order regroup` or `/order rally`, or when you leave the region, leave the group, mount a horse or log out. |
| `/follow`, `/camp off` | Your party bots break camp and follow you again. Also `/order follow`, or `follow` alone in `/group`. The original client has its own `/follow` (follow your target), so if `/follow` does nothing for your bots, use `/camp off`. |
| `/order rally` | Brings your stuck or lost party bots to you. Bots that can walk to you walk. A bot in another region or more than 3000 away is brought straight to your side, and one that is still stuck 10 seconds later is brought too. It works only out of combat (in a fight, use `/order regroup`), and has a 30-second cooldown. A bot in a fight of its own is never moved out of it; it follows you once that fight is over. It ends `/camp`. Also `rally` alone in `/group`. |

`/spawn 40` and `/spawn 80` are **not** the raid-size commands. Use `/raid` first.

Helpers you `/spawn` level up with you while they are in your group. After you ding, each one catches up to your level once it is out of combat, with its specializations, spells, styles, equipment and pet brought up to date, so you don't need to respawn them. They never level down.

The aggressive/defensive commands control your /spawn helpers and hired companions, not gamebots.
The `/raid` command does not implement Darkness Falls raid AI. In the v0.32/
v0.32b Darkness Falls Beta, Legion, the hardest level-70+ encounters,
unreachable flying targets, and unverified routes are excluded from ordinary
autonomous bot goals.

For the complete advanced reference, see **ALL SERVER COMMANDS.txt** inside the
download. That file separates normal-player, GM and administrator registrations.
