---
version: 1.2.3
section: Setup and launcher
---
- **The game folder's own files say Living Server** (#847). The base game left four files in the folder with the old
  name, which the rc.5 install showed. `EDITION.txt` read "Offline DAoC 0.37 - no custom class", `QUICK COMMANDS.txt` and
  `ALL SERVER COMMANDS.txt` were headed "OFFLINE DAOC", and `START OFFLINE DAOC.cmd` opened with "rem Offline DAoC 0.37".
  Living Server now replaces them, as it already does the readme and notes. The command reference is the current one,
  with every Living Server command. The start file keeps its name and opens the launcher as before; only its comment
  changed. A rollback puts the base game's files back. `check_brand.py` now reads the old name in any case ("OFFLINE DAOC"),
  as well as the full command reference. It also fails when one of the base game's player files has no Living Server
  replacement. `make_command_reference.py` writes the folder's copy and its patch entry along with the file.
