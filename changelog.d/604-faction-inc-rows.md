---
version: 1.2.3
section: RvR
---
- **Every /faction inc can be checked against what its bot saw** (#604; tests only). rc.5's transcript check listed two
  field incs as naming the wrong realm. Neither was a field inc: one was the frontier alarm ("6 mids at Hlidskialf Faste, who
  wants to fight") and the other a thread's answer from the realm's sightings ("heard 6 hibs at breifine, just now"). Neither
  wrote its own `RVR_VOICE_EVENT` row, and the alarm's `CHAT_SAY` row had no `id=`, so the check compared each with another
  group's inc of another realm. Both now write their row (`kind=Inc channel=faction said=1`) with the realm and count the line
  was made from, and a bot's /faction line from the alarm names its speaker. What the lines say is unchanged.
  `UT_RvrFactionIncRows604`, `test_session_transcript.py`.
