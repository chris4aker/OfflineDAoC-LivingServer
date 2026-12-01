---
version: 1.2.3
section: Bots and companions
---
- **`/camp` and `/follow`: your party bots hold a spot while you pull** (#846).
  - `/camp`: your `/spawn` and `/raid` helpers, hired and `/bot` companions, and the gamebots in a group you lead hold
    the spot you stand on. They defend themselves, heal, rest there, and fight what you bring back to them. They don't
    follow you out. `/camp` again moves the camp to where you stand.
  - `/follow` or `/camp off`: they break camp and follow you again. If your client keeps `/follow` for following your
    target, use `/camp off`.
  - `/aggressive`, `/defensive` and `/hold` still decide what they fight at the camp. `/order attack` and
    `/order assist` take them out for that fight, and they walk back after it. `/order regroup` and `/order rally` end the
    camp, and so do leaving the region, leaving the group, mounting a horse and logging out.
  - Also `/order camp` and `/order follow`, or `camp` and `follow` alone in `/group`. Log: `GROUP_CAMP`.
- **`/order rally`: bring stuck or lost party bots to you** (#898).
  - Bots that can walk to you walk. A bot in another region or more than 3000 away is brought to your side, and so is
    one still stuck 10 seconds later.
  - Out of combat only, with a 30-second cooldown. In a fight, use `/order regroup`. A bot in a fight of its own is
    never moved out of it; it follows you once that fight is over.
  - Gamebots outside your group are never moved. Also `rally` alone in `/group`. Log: `GROUP_RALLY`.
