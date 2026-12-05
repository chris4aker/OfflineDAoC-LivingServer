---
version: 1.2.3
section: Setup and launcher
---
- Saving Settings is all or nothing: if something can't be saved (for example Make me a GM before your account exists), nothing is changed and the message says which part stopped it. Before, part of a save could be written before the error. A world missing the XP or announcement rows no longer fails to save them. (#1123)
- Closing the launcher while the server runs now asks: stop the server cleanly and close, leave it running and close, or cancel. With unsaved Settings edits it asks to save, discard or cancel, also when the launcher closes to install an update. (#1122)
- A launcher reopened while its server still runs now stops that server cleanly (the world is saved) instead of only offering to force-close it; force-closing is offered only if the server doesn't stop within a minute. (#1122)
- Worlds installed with Setup follow new default settings again: Setup's recommended settings had been saved as if you had chosen each one, so later improvements to the defaults never reached them. Setup now saves them as defaults. At the first start of this version, an existing world is repaired only when Setup's own save can be recognised for certain: it must be the first save of settings in that world, and it must include Setup's suggested XP ranges. Each setting from that save that you never changed then moves to the current default (for example the bot schedule, off since 1.2.1). If there is any doubt, the world is left as it is and the server log says why. Settings you changed after Setup are never touched. (#1124)
