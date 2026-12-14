---
version: 1.3
section: Tools
---
- **Grafana Cloud kit: move an old Grafana Agent to Alloy** (#650, part of #647). An optional script for Ubuntu,
  `tools/grafana/cloud/migrate-agent-to-alloy.sh`, moves a Grafana Agent (static mode, end of life) to Alloy in steps
  the player approves one at a time: back up, install the kit's pinned Alloy, convert (with a copy that hides every
  password), switch over, check, and roll back if needed. The two never run at once, and the switch-over waits for the
  player's choice when system logs from `/var/log` would keep shipping. On Windows the runbook gives guidance only.
