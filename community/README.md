# Shared results

Each `.json` file here is one set of tested CruxDesk settings with the measurement behind it. CruxDesk reads this folder only when someone asks it to look for settings.

To add yours, open **Optimize**, run **Benchmark**, then press **Share**. CruxDesk shows exactly what will be published and opens GitHub so you can send it as a pull request.

A file is accepted only if it:

- changes speed settings from a fixed list, each within a safe range,
- holds no paths, chats, user names or computer names,
- comes from a real engine, with three or more runs and every answer check passed.

Files are named after the graphics card and model. The regression tests check every file, so a pull request with a bad one fails.

Results are reported by the people who send them and are not verified. A file marked `recorded engine test` comes from a written record of a run made outside CruxDesk.
