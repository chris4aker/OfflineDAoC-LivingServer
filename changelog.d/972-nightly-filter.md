---
version: 1.2.3
section: Tests
---
- **The nightly repeat check runs every group-order harness** (#972). Its filter held `UT_GroupOrders667`, which missed
  `UT_GroupOrdersKite667Harness` and the Control, Menu, Pbaoe, Retreat, Rez, SpreadStack and Sprint classes; it now holds
  `UT_GroupOrders`, and `test_nightly_repeat.py` fails when a `UT_GroupOrders*667*` class is left out.
