---
version: 1.3
section: Tools
---
- **Grafana Cloud kit: move an old Grafana Agent to Alloy** (#650, part of #647). An optional script for Ubuntu,
  `tools/grafana/cloud/migrate-agent-to-alloy.sh`, moves a Grafana Agent (static mode, end of life) to Alloy in steps
  the player approves one at a time: back up, install the kit's pinned Alloy (Grafana's key fingerprint checked),
  convert (with a private copy that hides passwords and tokens), switch over, check, and roll back if needed. The two
  never run at once, and any failure during the switch-over brings the Grafana Agent back. The switch-over waits for
  the player's choice when system logs (`/var/log` files or the journal) would keep shipping, or when the conversion
  dropped part of the settings. On Windows the runbook gives guidance only.
