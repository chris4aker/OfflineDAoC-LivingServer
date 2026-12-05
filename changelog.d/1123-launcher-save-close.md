---
version: 1.2.3
section: Setup and launcher
---
- Saving Settings is all or nothing: if something can't be saved (for example Make me a GM before your account exists), nothing is changed and the message says which part stopped it. Before, part of a save could be written before the error. A world missing the XP or announcement rows no longer fails to save them. (#1123)
- Closing the launcher while the server runs now asks: stop the server cleanly and close, leave it running and close, or cancel. With unsaved Settings edits it asks to save, discard or cancel, also when the launcher closes to install an update. (#1122)
- A launcher reopened while its server still runs now stops that server cleanly (the world is saved) instead of only offering to force-close it; force-closing is offered only if the server doesn't stop within a minute. (#1122)
- Worlds installed with Setup follow new default settings again: Setup's recommended settings had been saved as if you had chosen each one, so later improvements to the defaults never reached them. Setup now saves them as defaults, and at the first start of this version settings Setup wrote that you never changed move to the current defaults (for example the bot schedule, off since 1.2.1). Anything you changed yourself is kept. (#1124)
