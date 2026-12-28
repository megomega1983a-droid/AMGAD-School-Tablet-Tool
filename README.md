# AMGAD School Tablet Tool

Windows tool for reading device information (ADB) and reading the PIT
table in Download mode, with a built-in Brom module for SM-T509.

## Download V7 (ready to run)

Download the single ready package from the V7 GitHub Release:

- `AMGAD-School-Tablet-Tool-V7-BromReady.zip`

The ready package is published as a Release asset because it is larger
than GitHub's per-file repo limit. Unzip it, then run
`AMGAD School Tablet Tool.exe` from inside the `AMGAD-School-Tablet-Tool`
folder. Keep the other files next to the exe.

## Source layout

- `src/` — the main tool (C# / .NET, Windows)
- `BromModule/` — the Brom module source (Avalonia / .NET 9), loaders and bins
- `README_AR.txt` — Arabic notes for V7
- `T509_BROM_INVENTORY_AR.txt` — Brom module inventory (Arabic)
- `DOWNLOAD_V7_AR.txt` — Arabic download/run instructions for the V7 zip

## Current V7 state

- Read Info / Refresh over ADB, and Probe / Read PIT in Download mode
  (read-only).
- Check Brom Module Files and Open Brom Module are available.
- Write operations (Format / Remove MDM / Disable Knox in the main tool,
  and the Brom write buttons) are disabled in V7.

See `README_AR.txt` for the full Arabic V7 notes.
