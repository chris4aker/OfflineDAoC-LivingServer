---
version: 1.2.3
section: Bots and companions
---
- **Enchanters, Cabalists and Spiritmasters cast their damage shields again** (#879, #567). This applies to bots of
  every kind: hired and `/bot` companions, `/spawn` helpers and gamebots.
  - Their timed damage shields (on a groupmate, the group, themselves or the pet) are ordinary buffs again. Before,
    every damage shield of these three classes was blocked, so an Enchanter never shielded its party or its tank.
  - The pet focus shield, a channel that holds the caster still, is still cast only by its own combat decision: on a
    pet that is tanking, with power to spare and nothing hitting the caster.
  - `AutonomousPetSupport.RequiresManagedPetFocusShield`, `UT_ParallelCasterPetSpells`. **Tests only.**
