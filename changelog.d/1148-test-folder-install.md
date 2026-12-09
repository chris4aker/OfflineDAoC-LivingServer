---
version: 1.2.3
section: Setup and launcher
---
- **"Install into a new test folder" installs the test build again from an updated install** (#1148). The new folder
  got a copy of the current Living Server server and launcher but not the install records that let the build's
  installer recognise them, so the installer called them unknown and installed nothing. The records now go with the
  copy (the backups they describe stay in the current install), so the test build installs, and a rollback in the
  test folder undoes only what was installed there.
