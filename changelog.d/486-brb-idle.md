---
version: 1.2.3
section: Chat
---
- **"brb" means brb** (#486): when a gamebot in your group says "brb" or "afk", it really steps away. It stays on follow, the way a player on /follow did when away from the keyboard, but it takes no pulls, starts no fights and casts nothing, for the time it named ("afk 5" is five minutes) or for half a minute to three minutes, until it says "back". A fight in your group, or anything hitting it, brings it back at once. Companions are never affected, and a player typing "brb" never stops a bot.
