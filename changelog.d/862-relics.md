---
version: 1.2.3
section: RvR
---
- **Bots carry relics properly** (#862). A bot that lifts a relic now keeps it as a real carrier: the relic glows on it, it drops the relic where it falls when it dies, and it can no longer walk a relic home after releasing. Before, a bot's pickup broke partway, so /raid companions vanished and dropped the relic again, and a dead gamebot could keep the relic through its release. A pickup that fails now leaves the relic where it was.
