---
version: 1.2.3
section: The server
---
- **Turning on game metrics no longer stops the server at start** (#873). A server build now ships its OpenTelemetry
  libraries (1.20.1) with GameServer.dll, as it already does CoreBase, CoreDatabase and CoreServer. Before this, an
  installed game kept the base release's 1.15.0 copies, and `MetricsEnabled=true` stopped the server with "Could not
  load file or assembly 'OpenTelemetry.Instrumentation.Runtime'". ROLLBACK.cmd puts the old copies back. Metrics stay
  off by default, and if they can't start the server now logs why and keeps running without them.
