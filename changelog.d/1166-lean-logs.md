---
version: 1.2.3
section: Fixes
---
- **Much smaller server logs** (#1166). The server no longer writes its moment-to-moment bot RvR decisions to its logs, which took about 2.5 GB of disk a day. Warnings, errors and the hourly summaries are still written, so a crash or a stuck bot can still be looked into. Logs now take a few hundred MB instead of several GB.
