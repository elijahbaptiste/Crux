<div align="center">

<img src="../app/icon.svg" alt="" width="72">

<h1>Shared results</h1>

<p><strong>Settings that were measured on real hardware.</strong></p>

<p><a href="../README.md">Crux home</a> · <a href="../app/README.md">CruxDesk</a> · <a href="../engine/README.md">CruxVK</a></p>

</div>

Each `.json` file here is one set of tested CruxDesk settings with the measurement behind it. CruxDesk reads this folder only when someone asks it to look for settings.

## Add yours

Open **Optimize**, run **Benchmark**, then press **Share**. CruxDesk shows exactly what will be published and opens GitHub so you can send it as a pull request.

## What is accepted

A file is accepted only if it:

- changes speed settings from a fixed list, each within a safe range,
- holds no paths, chats, user names or computer names,
- comes from a real engine, with three or more runs and every answer check passed.

Files are named after the graphics card and model. The regression tests check every file, so a pull request with a bad one fails.

> [!NOTE]
> Results are reported by the people who send them and are not verified. A file marked `recorded engine test` comes from a written record of a run made outside CruxDesk.
