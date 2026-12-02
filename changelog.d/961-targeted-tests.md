---
version: 1.2.3
section: Tools
---
- **Targeted test runs on GitHub's runners** (#961): `tools/ci/targeted_tests.py` starts the new `targeted-tests` workflow for one branch and one test filter and waits for its verdict, so development test runs and review checks no longer queue on one shared build machine.
