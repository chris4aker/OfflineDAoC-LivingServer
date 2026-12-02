---
version: 1.2.3
section: RvR
---
- **Fight calls in RvR** (#604 steps 2-5; owner decision 108A). **Tests only.**
  - **In your group:** in the frontier, a battleground or Darkness Falls, gamebots in your group call what they really see: "inc 4 mids mmg", their own mez, stun or root ("im mezzed", "demez pls"), "rez pls" when they die, and "rp" after a kill the group fought for.
  - **Target calls:** in a party a gamebot leads, the leader calls the target by class ("assist me, druid").
  - **Volume:** busy in a fight and quiet out of it, at most one call every 2 seconds and 12 a minute per group, counting the ordinary group calls too. Each realm gets one inc every 20 seconds. Your group's PvE "inc" and "add" lines stay quiet while enemies of a realm are in view.
- **Field incs in /faction** (#528 step 2.3): a gamebot that saw enemies in the field calls their realm, a rough count, full groups ("2fg") or a zerg, and the nearest milegate, road or camp. Only what it saw itself counts.
- **Battlegroup chat** (108B): when you are near a gamebot battlegroup's lead, it may invite you to its chat group: at most once every 10 minutes, never in a fight, and never again that session if you say no or leave it. Accept, and you hear its incs, target, regroup and fall-back calls in /cg. `/cg leave` leaves as usual, and the chat group closes when the battlegroup ends.
- **For testers:** `session_transcript.py --rvr-calls` checks every RvR call line against the fight event row (`RVR_VOICE_EVENT said=1`) it came from, and lists any call with no row or any call that contradicts its row.
