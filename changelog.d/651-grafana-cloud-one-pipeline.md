---
version: 1.2.3
section: Tools
---
- **Grafana Cloud kit: one privacy filter for local and Cloud** (#651, part of #647). The Cloud kit's logs now go
  through the same generated, fail-closed row filter as the local stack (`tools/grafana/alloy/config.alloy`, #628), in
  place of its own sanitizer, so both ship exactly the same rows. The log-derived gauges keep their names and come from
  a separate numbers-only pipeline. The filter gains two labels the Cloud dashboards need, `level` and `instance`, and
  the dashboards' log panels read `row`. The kit's settings use the local kit's names (`LOKI_*`, `OFFLINEDAOC_*`) plus
  `PROM_*`; the old `GC_*` and `LS_*` names are still read for one more release. See docs/GRAFANA.md.
