---
version: 1.2.3
section: RvR
---
- **Fight calls start from what the group really saw** (#604 step 1). A gamebot group's fight board now notes each
  callable moment of an RvR fight: enemies of a new realm coming into view (with their true count and the nearest
  milegate or landmark), the main assist's new target, an enemy the group fought going down, a member dying, a member
  mezzed, stunned or rooted and freed again, a caster running out of power, and the group falling back or regrouping.
  Nothing is said yet; the server log records them (`RVR_VOICE_EVENT`), and the group and realm calls that follow are
  made only from these events.
