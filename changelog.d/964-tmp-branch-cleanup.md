---
version: 1.2.3
section: Tools
---
- **Throwaway test branches clean themselves up** (#964): the new daily `tmp-branch-cleanup` workflow deletes the `tmp/` branches that mutation and review checks leave behind once they are a day old, keeping any an open pull request still uses.
