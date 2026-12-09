# DAoC - Living Server 1.2.3: release notes (draft)

The text below the line is the draft of the GitHub release notes for 1.2.3. It lists only what changed since 1.2.2;
[RELEASE-NOTES-1.2.md](RELEASE-NOTES-1.2.md) still describes the whole of Living Server. Publish it as Latest, not as a
pre-release: the launcher's update check reads GitHub's latest release. It was written from the 1.2.3 block of
[CHANGELOG-LIVING-SERVER.md](../CHANGELOG-LIVING-SERVER.md) and the `changelog.d/` fragments of 1.2.3 on main
(the Logs, Docs, Tests and Tools sections left out as not player-facing). What has been seen in a played game is
tracked in [OPEN-WORK.md](OPEN-WORK.md) and the issues, not here.

Before publishing:
- **Voice (AGENTS.md, "Be honest in reports"):** the text below the line says what changed for players, clearly and
  confidently, with no testing-status framing and no word on where or by whom a change was checked.
- **Fragments merged after this draft:** add their player-facing changes to the matching section.
- **Known issues:** filled in (memory growth, the Prydwen Keep courtyard frame rate); update them if anything changes before publishing.
- **Build name:** `ForkBuildInfo.BuildName` must read `1.2.3` and the changelog heading `## 1.2.3 — <date>`
  (`tools/release/check_versions.py --tag v1.2.3` checks both).
- **Files table:** the Setup row must keep exactly `(filled in when the exe is built)` and the zip row exactly
  `(zip SHA-256: filled in by hand at publish)`; the workflows replace those. From 1.2.3 the files are
  `DAoC-LivingServer-Setup-1.2.3.exe` and `DAoC-LivingServer-1.2.3.zip` (plus the copy under the old package name for
  1.2.x launchers).
- Nothing below the line may contain a parenthesis that opens with the word "owner": the publish check reads it as a
  placeholder left in.

---

# DAoC - Living Server 1.2.3

*Offline. Never alone.*

> DAoC - Living Server is an unofficial, free, non-commercial fan project. It is not affiliated with, endorsed by or
> connected to the makers or publishers of Dark Age of Camelot, who own the game. The full notice is in the launcher's
> **About** and in [CREDITS.md](https://github.com/chris4aker/OfflineDAoC-LivingServer/blob/main/CREDITS.md).

The biggest Living Server update since 1.2. In short:

- **Your group fights like a real group.** Give your companions and grouped bots orders in a fight with `/order`
  (attack, assist, focus their healer, crowd-control, bomb, kite, rez, retreat and more), park them with `/camp`, and
  they spot, peel, spread out and follow your target in RvR on their own.
- **Smarter gamebots and parties.** Parties hunt camps that suit their level, fight one kill target, stop pulling purple
  monsters, meet where everyone can get to and answer your invites the way players did.
- **RvR, battlegrounds and sieges.** Gamebot groups open on one target, chain their crowd control, bomb mezzed piles,
  use their realm abilities and run to their guards when beaten. Warbands roam as battlegroups, each realm fields a
  zerg, siege engines are built in sight and crewed, and relics can be carried again.
- **Bosses and raids.** A new Fomor City raid, raid tanks who hold the boss for the whole raid, healers who keep their
  power, and fixes for Legion, Summoner Roesia, Myrddraxis, Jailer Vifil and more.
- **Period combat rules.** Interrupts, crowd control immunity, evade, block, guard, multi-attacks, attack speed, stealth,
  Vanish and True Sight work as they did in the era, and gamebots in RvR follow the same rules you do.
- **Bot chat.** No more "dunno" as an answer: bots answer new-player questions, follow-ups, "where is that?" and class
  choices, and /faction reads as one conversation.
- **A redesigned launcher** with one Settings tab, explanations for every setting, and a richer bot roster.
- **Stability and memory.** Long sessions use less memory (see Known issues), the server no longer stalls on bots' gear
  checks, and several crashes that removed bots from the world are gone.

It plays on the **original game client**. Everything Living Server does is still described in the
[1.2 release notes](https://github.com/chris4aker/OfflineDAoC-LivingServer/blob/main/docs/RELEASE-NOTES-1.2.md).

---

## What's new

### The name: DAoC - Living Server

- **Setup, the launcher, its shortcuts and the Start menu read "DAoC - Living Server".** New installs go to
  `C:\Games\LivingServer`; existing installs stay where they are and keep updating.
- **The launcher is now `DAoCLivingServer.exe`.** Your game folder keeps an `OfflineDAoC.exe` that opens it, so your
  shortcuts and the game's start file still work.
- **The game folder's readme, command lists and notes are Living Server's own,** with every Living Server command.
  `ROLLBACK.cmd` puts the earlier files back.
- **ABOUT** in the launcher shows the license and every project and person whose work is in Living Server.

### Your group: orders, camps and teamwork

These work for your `/spawn` and `/raid` helpers, hired and `/bot` companions, and the gamebots in a group you lead.

- **`/order` gives your group an order for the fight.** Each lasts until your next order or the end of the fight, then
  your earlier stance comes back. Give it as a command, a macro (`/macro Atk /order attack`) or the word alone in
  `/group` ("attack", "rez", "retreat"...). `/order` alone lists them, and one of your bots answers in `/group`.
  - `attack`: everyone goes for your target now, tanks and your pet too. In RvR a bot warns you if it looks like a
    losing fight, and goes in anyway.
  - `assist`: they fight only your fight and switch when you switch.
  - `hold`: they only fight back what attacks them.
  - `regroup`: they break off and come back to you.
  - `focus`: they go for the nearest enemy healer they have noticed.
  - `cc`: one of them holds your target with its best mez, stun or root, and the rest leave it alone.
  - `pbaoe`: your point-blank casters run in and bomb your target's pile together.
  - `kite`: casters and healers step back from enemy melee in short legs while your melee hold a line.
  - `spread` and `stack`: healers and casters spread apart behind the front, or everyone holds close to you.
  - `rez`: everyone who can rez raises your dead at once, even in a fight, healers first.
  - `retreat`: drop the fight and run to the nearest keep or tower your realm holds, or your portal keep.
  - `sprint`: the gamebots in your group sprint while they move.
  - `rally`: bots that are stuck or far away walk to you, or are brought to your side (out of combat, 30-second
    cooldown).
- **An order menu.** Right-click a bot of your group to get every order as a link; a hired companion's window has an
  `[orders]` link to the same menu.
- **`/camp` and `/follow`.** `/camp` makes your party bots hold the spot you stand on: they rest, heal and fight what you
  pull back to them. `/camp` again moves the camp; `/follow` or `/camp off` brings them along again.
- **`/hold`.** Every bot in your group only fights back what attacks it until you type `/aggressive` or `/defensive`.
  Healers keep healing. Use it to sneak past a fight or wait at a keep.
- **Your group fights your target, in RvR and in PvE.** When you attack, cast at or send your pet at something, the
  damage dealers in your group take it before whatever they were fighting. Tanks keep guarding and peeling, healers
  keep healing, and mezzed or rooted targets are left alone.
- **In RvR your group no longer waits for you.** In the frontier, the battlegrounds and Darkness Falls your bots spot
  enemies the way gamebots do and go for them in the period kill order (healers, casters, fighters, pets last), size up
  a fight before they open, stay close to you (2,000 on `/aggressive`, 1,000 on `/defensive`) and no longer chase a
  runner across the zone. They leave keep guards alone unless you attack them.
- **Attack formation.** In an RvR fight your casters and healers stand behind the tanks, spread so one mez can't catch
  two, and never more than 1,000 from you.
- **Your tank peels in RvR.** It pulls enemies off your healer first, then casters, then you, puts Guard and Intercept on
  whoever is being hit, keeps Protect on the healer and stuns the attacker when it can.
- **Enemy pets are handled class by class.** A Necromancer's pet is killed (it is the Necromancer); other pets are left
  to the bot they hit and the tank, while the rest of your group goes for the pet's owner.
- **Gamebots in your group follow your lead in RvR:** you are the main assist, they crowd-control the others, and they
  never retreat or open a fight on their own.
- **`/assist <name>` finds the bots in your group.**
- **`/buff refuse`.** Stop bots casting a buff on you and your pet, for example a damage shield that breaks your mez:
  `/buff refuse ds` (any short name from `/buff help`, several with commas). `/buff refuse` lists your refusals and
  `/buff allow ds` or `/buff allow all` takes them back. Right-clicking a bot's buff off counts as refusing it.
  Refusals are saved with your character; buffs from other players are never affected.
- **`/spawn` helpers level up with you.** After you ding, each helper catches up to your level once out of combat, with
  its spells, styles, equipment and pet brought up to date.
- **Hired companions learn from PvP kills,** never past your level, and never taking from your own share.
- **A healer whose companion did the damage gets his share of the kill.** Your realm points, experience, bounty points
  and coins from an RvR kill can only go up with companions in your group, never down.
- **`/classes` shows the builds `/spawn` accepts**, and `/spawn shaman buffer` now tells you "buffer" is a role and lists
  the real builds.
- **Bots help with Morgana's quest fight:** when your Albion level 50 epic event starts, your companions and grouped bots
  go for her two demons. They never attack Morgana.
- **Companions follow you through Darkness Falls,** down and back up the entrance stairs.
- **Companions keep up with you on hills,** instead of falling behind on every climb.

### Companions and bots play their class

- **Healers heal like era healers:** they start at about two-thirds health, heal the tank first, use the small heal
  before the big one, keep a heal over time on a tank as a fight wears on, and group heal only with three or more hurt.
  You'll notice it first in your own group.
- **Casters choose spells like veterans:** a fixed rotation instead of random picks, no wasted root, mez or nearsight on
  the monster being killed, a moment for the tank or pet to take the monster first, and utility spells in play (a
  Cabalist's Life Transfer, Amnesia, Confusion and Nearsight in RvR).
- **Buffers buff like a veteran buffer:** weapon buffs only to weapon users, regeneration and spec buffs first when
  concentration runs short, tanks before casters, players before pets, and nothing wasted on classes or pets that can't
  use it. Hired buffers have a new **Buff priority** option in `/hire options`.
- **Companions cast the spells of the lines they trained,** up to the points they put in, as a player does.
- **Enchanters, Cabalists and Spiritmasters cast their damage shields again,** on pets. Bot buffers no longer put damage
  shields on you, your groupmates or themselves, so a shield no longer breaks the root or snare on the add your group is
  holding.
- **Runemaster and Theurgist companions keep the group's bladeturn up in a fight,** and a gamebot Runemaster in your
  group does too. Hired Runemasters have a new **Group bladeturn** option.
- **Tanks trained in shields fight with sword and board,** and a bot carrying two weapon sets uses the one it trained.
  Your hired companion keeps the set you readied for it, and bots no longer swap weapons back and forth.
- **Melee hybrids keep swinging through their instant spells** (Reavers, Paladins, Thanes, Champions, Wardens and the like).
- **Archers open with Critical Shot,** and a Hunter's pet waits for it.
- **Performers keep their song, and Paladins and Wardens their chant, when hit in melee.** Two singers on one song no
  longer leave the group at 0 endurance.
- **A Necromancer bot whose pet dies runs for cover** and resummons, and bots now finish off an enemy Necromancer once its
  pet is dead.
- **A Hibernian Bard can be a bot party's healer** when no Druid or Warden is around.
- **Raid and party roles follow spec:** real healers take the healer slots, and shield tanks are main tank and puller.
- **Bots fire only their own class's style proc,** and heals cast their attached heal-over-time, cure or damage
  reduction.
- **Warden bots keep their travel chant through short stops.**
- **No more swords in a shield hand** for classes that can't swing an off-hand weapon.

### Smarter gamebots and parties

- **Parties hunt at their level.** Low-level parties form only with levels that can hunt together, pull only up to orange
  to their lowest member (red for a full eight), go around purple monsters on the road and to the meetup, and give up a
  camp where only harder monsters are left.
- **Solo bots find camps that aren't grey,** keep a hunting ground near where they already hunt, move up when their
  kills turn green, and remember the monster that killed them rather than blaming the camp.
- **Albion and Midgard bots find as many hunting camps as Hibernia's,** so the realms level at a similar pace.
- **One kill target:** a gamebot party fights the tank's target, so a pull dies one monster at a time.
- **Better pulls:** parties pull from where they stand, give up a ranged pull they can't make, and move on after about 11
  minutes without a pull instead of standing at an empty camp.
- **Places they can't win:** a party that loses members to monsters far beyond it ends its task there, and other parties
  of its level avoid that spot for a while. Town trips and horse landings avoid known killing spots too.
- **Meetups that work:** parties meet where every member can get to in time, wait longer for a member coming from far
  away, and pick camps they can reach.
- **Over zone borders:** party members follow their leader across a border instead of standing at it, and party healers
  walk to a fallen member to raise them (but not into what killed them).
- **Gamebots answer your `/invite` as a player would:** they say no to a big level gap, finish their fight first, may
  leave their own group for you, and accept after a natural pause. Bot-led groups take a few seconds to answer your /lfg
  and don't invite you from across the realm; an unasked "want in?" waits for your yes.
- **"brb" means brb:** a gamebot in your group that says "brb" or "afk" really steps away for that time, and comes back
  at once if your group is attacked.
- **Logging out and wipes look like players:** a bot says goodbye, sits and then leaves; after a wipe each bot releases
  in its own time.
- **Bots look more alive:** a follower looks around instead of snapping back to its leader, a resting bot stays seated
  until it moves, a standing party is no longer a perfect ring, bots take a breather after a kill, and a bot's emote
  prints its line in your chat window.
- **Gamebots no longer crowd the NPCs you click** (merchants, trainers, stable masters, healers) or stand on the last
  point of a horse route.
- **Gamebots leave a monster another player or group is fighting** or has just pulled.
- **New players join, veterans retire.** When a realm runs short of low-level gamebots, new level 1 characters join and a
  quiet level 20+ gamebot retires, so the roster keeps its size. Retired bots keep everything and show as "Retired" in
  the launcher. Your guildmates, friends and grouped bots never retire.
- **Bot goals on every world:** a world without saved Bot Goals uses exactly the defaults the launcher shows, and the
  defaults send more bots to the battlegrounds (10% at levels 15-19, 25% at 20-35). A saved Bot Goals file still at the
  1.2.2 defaults moves to the new ones once; one you changed is kept.
- **Only level 45-50 gamebots go to the frontiers for RvR.** Levels 20-35 play their RvR share in their own
  battleground, and 36-44 level in PvE instead.
- **Whole bot groups visit the battlegrounds together,** led by their leader, and the battlegrounds keep refilling.
- **Gamebots hunt the restored monsters of the Muire Tomb.**
- **Patient crafters act patient:** they take a stranger's coin on delivery and come further down when you haggle.
- **Realm minstrels sing the lore.** A Minstrel, Skald and Bard in each realm's capital and busiest towns sing five
  original songs of their realm's legends; idle adventurers stop to listen and cheer.
- **Mark bots as bots in /who** is a new launcher option (off by default: bots look like players).
- **Bots stop pacing at zone borders and high rims:** fixes at the Cruachan Gorge / Connacht border and on the high
  mountain rims along many Hibernian borders, a cut-off floor in Krondon, cut-off ground on the way to Caer Hurbury,
  and cut-off floors inside Albion and Midgard keeps. A bot that has to be moved is moved out of your sight.

### RvR, battlegrounds and sieges

**Gamebots play by your rules**
- **In RvR, gamebots follow the player's PvP rules:** crowd control immunity, interrupts, critical hit caps, facing,
  line of sight, stealth speed, sprint, regeneration and resurrection sickness are the same for a gamebot as for you.
- **One set of stealth rules.** Enemy gamebots no longer uncover you like monsters do; they find a stealther by sight
  and chance, as players do, and bot stealthers pay the player's costs. See Hidden against archers is at its 1.62
  strength. Training dummies no longer uncover stealthers.
- **Gamebots and companions get the resists on their gear.** Their armour's resists used to count for nothing and
  their resist buffs had no cap; both now follow your rules, so bots take less damage from spells and weapons, in RvR
  and in raids.
- **Vanish and True Sight follow the 1.65 rules** for players and gamebots alike.
- **Stealther bots travel hidden** and open from stealth like players, and run when their edge is gone.

**Group tactics in the field**
- **Gamebot groups open on one target** in the era's kill order, open with their area mez on your pile, chain stuns and
  roots when a mez ends, and walk their bombers in on a sleeping pile.
- **They use their big realm abilities:** Speed of Sound, Mastery of Concentration, Bunker of Faith, Perfect Recovery,
  Vanish, True Sight and Quickcast, once a fight. Gamebots no longer buy Avoidance of Magic, which 1.65 removed.
- **Casters and healers stand at their spell range,** healers behind cover from enemy casters when they can.
- **They fight only enemies they have actually seen,** and look around during a fight to spot newcomers.
- **A beaten group runs to its guards** (the nearest friendly keep, tower or milegate) instead of into a lake, stops
  chasing a runner after a few seconds, and lone bots size up a fight before they start it and stop pacing in front of
  the same enemies.
- **After the kill:** a killer moves on instead of camping your corpse, and may taunt, gesture or bow over it now and then.
- **Bot RvR kills read like player kills** ("X was just killed by Y."), shown while you are in the frontier, a
  battleground or an RvR dungeon, or when you took part in the kill. Levelling at home stays quiet.
- **Fight calls:** gamebots in your group call what they really see ("inc 4 mids mmg", "im mezzed", "rez pls", "rp"),
  a bot leader calls its target by class, and /faction incs name only what a bot saw. A nearby gamebot battlegroup may
  invite you to its chat group to hear its calls.

**Battlegroups and zergs**
- **Warbands of one realm that meet link into a battlegroup** of up to three groups, sharing calls, heals and one
  target.
- **Each realm fields a zerg of 16-24 bots** that walks the frontier from milegate to milegate and goes to war as one
  when its lead group attacks or defends a keep.

**Keeps and sieges**
- **Siege engines are built in sight**, from a limited stock per siege, at most three to a door, and only rams and
  trebuchets on a battleground door.
- **Rams get a crew:** gamebot armies seat their melee at their rams, and friendly gamebots near your ram crew it too, so
  it hits as hard as a bot's.
- **Defenders repair doors with wood** the way players did, and operators stay on their engines.
- **Keep defenses fit the fight:** they match the attackers actually at the keep, stand down about ten minutes after you
  leave, don't answer one pulled guard, and split between two keeps besieged at once. A keep holding a relic keeps its
  full defense.
- **More varied wars:** different warbands answer each fight, each realm's siege balance follows its own keeps, a relic
  on the road no longer stops sieges in other frontiers, thinly held keeps sometimes draw a quick strike instead of a
  full siege, and the losing realm comes back to retake a keep only some of the time.
- **The army that takes a keep stays to claim it,** and bot guilds claim frontier keeps again. Siege calls say where to
  gather.
- **Albion's ice-bomb group** turns up now and then, mostly for keep fights, and Ice Wizards defend keeps first.
- **Bots out levelling answer a desperate defense** of a relic keep or a badly outnumbered keep.
- **Bot groups crowd-control keep guards at the door,** and caster companions save their power on doors.
- **Every claimable frontier keep starts at level 5,** including Dun nGed, Dun Da Behnn, Dun Ailinne and Dun Crauchon
  (raised once on existing worlds, unless a guild holds the keep or you changed its level).
- **Shut keep gates hold** for every monster's and bot's path.
- **Keep doors move you to the right side,** border keep doors no longer flap, and keep patrols survive a level change.

**Battlegrounds**
- **Gamebots fight as groups in the battlegrounds:** they form parties at their wave's muster and at the keep rally,
  fight as one battlegroup at the keep, wait until their wave is strong enough, and fight people before engines.
- **Keep storms clear the gate again** and close in on the gate guard they call.
- **Keep archers on the walls fight enemy bots at the gate.** Hunters, scouts and rangers standing on a keep wall now open fire on enemy bots below at the gate, as the guards on the ground always did. A guard on the same level still can't see a bot through a wall, and nothing changes for players.
- **Battleground spawn keeps are guarded** in Abermenai, Murdaigean and Caledonia, as Thidranki's are, so an enemy can't
  farm a realm at its own spawn.
- **Gamebots that out-level a battleground stay until they die,** and bots leave cleanly instead of looping at the entry.

**Relics**
- **You can pick up relics again.**
- **Bot carriers behave like player carriers:** the relic glows on them and drops where they die. Bots let you take a
  freshly dropped relic first, and a bot of your realm hands you its relic if you right-click it from close by.

### Bosses and raids

- **Fomor City has a raid.** Hibernia's 56 raiders take on Krackenschtein, Nogoribando, Anurigunda and then Myrddraxis.
- **Behemoth stays unfought and Morgana stays a quest host, by design,** as in the era.
- **Raid tanks hold the boss for the whole raid:** every raid boss gets a main and an off-tank, the nearest tank taunts
  him back off a healer, and tanks Protect the healer he is turning to. Summoner Roesia, Myrddraxis and Aidon now get a
  taunting tank too.
- **Raid healers keep their power:** Minstrels and Bards switch to their power song, Necromancers send power to the
  lowest healer, healers short of power heal only the badly hurt, and healers no longer pile heals on a tank already
  being healed.
- **Raid sizes adjust more gently:** a win trims a raid's size a little, a loss adds more, a win that needed the Epic
  Special Forces adds a little, and a raid never drops below its period size. The period sizes are unchanged.
- **Raids stop feeding a lost fight:** returning raiders wait when the boss is out of his room or the fight has stalled,
  a boss dragged past his leash ends the try, a lost fight on Myrddraxis's heads (and other bosses whose adds die first)
  counts as a try, and raids regroup out of the boss's reach after a wipe.
- **Legion:** the Chamberlain is fought on his own, away from Legion, and a raider thrown into Behemoth's hall waits for
  Behemoth to move off the way.
- **Jailer Vifil:** the rescue team now reaches the jail, and his tunnel guardians no longer stack up.
- **Epic raids:** healers, casters and archers step out of a boss's area hit even while healing or fighting an add.
- **Raid musters:** a raid at 90% of its muster for ten minutes goes in short instead of timing out, a return wave
  reaches the muster sooner, and raiders who can't reach their post try another.
- **The Parthanan farms' Amalgamate Parthanan rises again** in Connacht, Lough Derg and Lough Gur.

### Period combat rules

- **Interrupts work as in the live game:** a hit starts an interrupt timer, and a spell is lost only if the timer still
  runs at its half-cast point (a bow shot at half draw). Bots learn to time their casts around it.
- **Crowd control and stacking:** a second stun or mez keeps the target held, roots overwrite a damage snare, taunts
  cancel speed buffs, and Speed of Sound takes snares and roots as it should.
- **Defense:** evade drops with more melee attackers and works in a 120-degree arc, guard uses the block rules, block
  rounds count one per attacker, and a guard against a bolt stops its physical half.
- **Hand to hand and Reflex Attack:** triples and quads at every spec, Reflex Attack counters only frontal hits.
- **Attack speed:** haste, Mastery of Arms and item bonuses stack as separate layers, and buffs on bots are no longer
  halved.
- **Damage:** style damage procs, item and style heal procs, archery crits after a weapon swap, damage adds per hand, and
  the damage caps with melee and ranged damage buffs work as they should. A gamebot's dual-wield swings count as dual
  wield.
- **Group XP when someone dings on the kill:** the others' share no longer drops.
- **Monsters, guards and pets** finish the spell or shot they started, no longer cast or shoot through walls away from
  you, see stealthed and mounted enemies who walk into their range (town and border guards), body pulls bring only the
  monster you pulled, monsters go home after a stun or root on the way, and a monster with no way home returns to its
  spawn. A monster's double attack swings its own weapon twice.
- **A realm ability used by a bot or monster** starts its reuse timer properly.
- **Ground targets stay where you put them,** on walls, ledges and in the air.
- **Charm, Animist turrets and Necromancer pets** behave as they should (a charm can't stick for good, turrets prefer
  close targets, Mastery of Concentration and Quickcast work through the pet).
- **The login and zoning immunity is a PvP rule only,** and Distraction lasts 6 seconds and fools only idle monsters.

### Bot chat

- **No "dunno" as the whole answer, in any channel.** A bot answers what it knows about itself and its group, or stays
  quiet.
- **New-player questions get answers:** where to go first, what con colours mean, how to send a tell, what to do after
  dying, how to respec or hire a companion, what the Realm Exchange is, and many more, with typos and period shorthand
  understood.
- **Follow-ups keep their subject:** "what lvl is it?", "who trains them?", "who sells them?" and "sorry i meant..." are
  read against what you were just talking about, and "anyone?" asks your last question again.
- **"Where is that?"** gets the town's zone and the way from where you are, and "where do I choose my class" gets your
  class's options and trainer.
- **Your hired companion and groupmates answer like the bots in /faction,** know where you are and whether you're coming,
  and answer within a few seconds.
- **Tells:** telling a bot where you are gets where it is and how to meet, not "lol".
- **/faction reads as one conversation:** group talk stays in the group, short answers name who they answer, no question
  ends on a laugh, and battle calls never carry a laugh or emoticon. A bot thanked for a rez it didn't give says so.
- **/lfg asks are said only when someone can read them,** and only say what is true. Battleground assault notices no
  longer repeat every few minutes.

### Houses, guilds, quests and the market

- **`/rent` and `/bountyrent`:** `/rent personal max`, `/rent guild max`, `/bountyrent personal max` and
  `/bountyrent guild max` fill the lockbox as far as your coin or bounty points go. `/rent guild` no longer hands you the
  gold as well, bad amounts are refused, and `/bountyrent` pays your own house.
- **House vaults, guild houses and consignment merchants:** vaults are removed with their house, a buyer no longer pays
  and gets nothing when a merchant's money record is missing, guild emblems show where they should, and /gc notes stick.
- **`/gc edit <rank> dues|withdraw`** sets the right permission.
- **The Realm Exchange:** a bot listing's 24 hours count only while the server runs, expired listings are cleared at
  start and hidden in the launcher.
- **Quests:** no more doubled or lost quests when two quest steps happen at once, and daily, weekly and monthly quests
  reset on time even if the server was off at midnight.
- **Gravestones survive a restart.**

### Items, crafting and merchants

- **Item and coin drop rates in the launcher:** Item drops (¼× to 2×) and Coin drops (½× to 2×), both 1× by default.
  Gamebots' own loot keeps the normal rate.
- **Period item corrections:** tower shields, enamels and dyes, Droom's caps, the Guthlac Great Shield, the Warshadow
  staves, Nokkvi's Vile Slayer, several weapons stuck at condition 1 and classic quest gear you couldn't wear. Copies you
  already hold are repaired too.
- **38 hidden crafting recipes can be made again.**
- **Fletchers sell arrows you can use** in your own realm's quiver.
- **Siegecraft says when an engine is built.**

### The original client

- **"Not available in this era"** on the character creation screen for the classes and races of later expansions.
- **Frontier portal stones open your war map again,** the keep hookpoint store shows its items and prices, spell
  tooltips and delves show your real values and cast times, and quest reward items can be delved.
- **Buff handovers are quiet:** no more burst of "weapon returns to normal" when a stronger buff takes over.
- **The group minimap updates** your groupmates' dots reliably.

### Launcher and Setup

- **One Settings tab, grouped by what you want to change,** with a search box. Every setting has a one-line summary and
  "What does this do?", changed settings are marked, each section can restore its defaults, and one bar saves or undoes
  everything. Nothing was removed.
- **The tabs are Active Population, World, Exchange and Settings.**
- **The roster shows each bot's personality, skill and guild,** and clicking a bot shows its activity, role, traits,
  gold, realm points, friends and nemesis.
- **The living world is always on:** bot voices, memory, guilds, crafters, personalities and the rest no longer have
  switches. If you had turned any off, your world turns it back on once.
- **The suggested experience rates are the default for every world:** yours ×3 at 1-19, ×5 at 20-34 and ×12 at 35-50,
  bots half that. A world that never changed its rates moves to them once.
- **"Check for updates" always answers,** including "No newer version was found" when you are up to date.
- **An Endurance rate** setting in the regeneration card, and endurance regeneration works again on worlds where it was
  stuck at nothing.
- **Worlds installed with Setup follow new defaults again,** for settings you never changed.
- **Saving is all or nothing,** and closing the launcher while the server runs asks whether to stop it cleanly.
- **A smoother launcher:** no freezes on deletes, roster clicks or refreshes, lists that fit their columns, a refresh
  that keeps your place, dialogs that fit at 125% and 150% scaling, and a taller minimum window.
- **START SERVER uses the game's own .NET,** and tells you why if the server closes at once.
- **Setup downloads the base game faster,** over several connections, picks up where it stopped, and cleans up after
  itself.
- **Updates keep coming if the project's GitHub address changes.**
- **Test builds:** a new **Offer test builds (pre-releases)** option (off by default) installs a test build into a new
  test folder, never over your game.

### Stability and memory

- **Long sessions use less memory:** bots that take a break no longer stay in memory, and monsters bots fight over no
  longer hold a system handle each. Memory still grows slowly over a long session (see Known issues).
- **No more server stalls from the bots' gear checks** or from bots picking their gear as they come online.
- **Saves are safer:** a failed save is retried instead of lost, and trading can no longer deadlock.
- **Timers no longer drift** over a long session.
- **Bots no longer drop out of the world** when a group disbands mid-thought, a Savage's target dies mid-buff, or a
  monster turns to a hidden bot.
- **A damaged navigation file is refused** instead of crashing the server.
- **Much smaller logs:** the server writes a few hundred MB of logs a day instead of about 2.5 GB.

### Commands

- **`/bonuses`, `/stats` and `/targetstats`** show the right figures, **`/stuck`** says what it will do, quiver items can
  be dropped on the ground, and names starting with "Sapph" are allowed.

## Known issues

- **Memory grows over a long session.** The server's memory keeps climbing slowly while it runs. Restart the server
  every day or two (**STOP SERVER**, then **START SERVER**; you don't need to close the game). If you leave your PC
  running for days, a full restart now and then also helps.
- **Low frame rate in the Prydwen Keep courtyard.** The frame rate drops in the courtyard, worst with the bindstone and
  the pack horse in view. It's fine inside the keep and everywhere else.
- Everything else:
  [docs/KNOWN-ISSUES.md](https://github.com/chris4aker/OfflineDAoC-LivingServer/blob/main/docs/KNOWN-ISSUES.md). Every
  change: [CHANGELOG-LIVING-SERVER.md](https://github.com/chris4aker/OfflineDAoC-LivingServer/blob/main/CHANGELOG-LIVING-SERVER.md).

---

## How to update

- **Have 1.2.2, 1.2.1 or 1.2:** in the launcher, **Check for updates**, then **GET UPDATE**. It installs only with the
  game and server closed.
- **Otherwise:** run `DAoC-LivingServer-Setup-1.2.3.exe`, or unzip `DAoC-LivingServer-1.2.3.zip` into your game folder
  and run `INSTALL.cmd` with the game and server closed.
- **What stays:** your characters, bots, guilds, bot memory, companions, settings and raid history.
- **To undo:** `ROLLBACK.cmd` puts every replaced file back.

### Files

| File | SHA-256 |
|---|---|
| `DAoC-LivingServer-Setup-1.2.3.exe` | (filled in when the exe is built) |
| `DAoC-LivingServer-1.2.3.zip` | (zip SHA-256: filled in by hand at publish) |

The release also carries the same package as `OfflineDAoC-LivingServer-1.2.3.zip`, so launchers from 1.2 to 1.2.2 find
the update.

### Credits

Every project and person whose work is in DAoC - Living Server is listed in
[CREDITS.md](https://github.com/chris4aker/OfflineDAoC-LivingServer/blob/main/CREDITS.md) and in the launcher's
**About**. GPL-3.0.
