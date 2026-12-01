---
version: 1.2.3
section: RvR
---
- **Relic raids: players can carry relics again, and bots carry them properly** (#862).
  - **Players can pick up relics.** Since 1.2 the server turned away every player's relic pickup without saying why.
  - **Bot carriers behave like player carriers.** The relic glows on the bot, and a bot that dies drops the relic where it falls; a released bot no longer walks a relic home. Before, a bot's pickup broke partway, so /raid companions vanished and dropped the relic again, and a dead gamebot could keep the relic through its release. A pickup that fails now leaves the relic where it was.
  - **Gamebots let you take a dropped relic first.** When you stand near a relic that has just fallen, the bots of your realm leave it to you for 20 seconds, as your /raid companions already did.
  - **Take the relic from a bot of your realm.** Right-click the bot carrying it from close by (250 units) and it hands the relic to you with a word, then escorts you home. If it can't, the system window tells you why.
