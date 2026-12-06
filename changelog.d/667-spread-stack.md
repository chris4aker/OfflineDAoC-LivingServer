---
version: 1.2.3
section: Bots and companions
---
- **Two more group orders: `/order spread` and `/order stack`** (#667 step 2a). They work in the frontier, the
  battlegrounds, Darkness Falls and the neutral battle dungeons; anywhere else your bot answers that they only work there.
  - **spread** (`spread out`, `scatter`): your healers and casters take their attack-formation places behind the front
    and apart, healers more than 350 apart, even before the enemy is in contact. With no enemy in sight they face your
    target, or the way you're facing.
  - **stack** (`stack up`, `stack on me`): every bot holds close to you, within 150. Casters and healers cast from
    there; fighters only fight what comes within reach of the stack, and anything that hits them.
  - Like the other orders they last until your next order or the end of the fight; then the attack formation goes back
    to its usual rule.
