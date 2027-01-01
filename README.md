<p align="center">
  <img src="src/Ryujinx/Assets/UIImages/Logo_OpenJinx.png" alt="OpenJinx" width="128">
</p>

<h1 align="center">OpenJinx</h1>

<p align="center">
  <b>A Ryujinx fork with built-in online support for OpenPak, Rustendo, Pando Project, and LinkSol.</b>
</p>

<p align="center">
  <a href="https://github.com/KKiiya/OpenJinx/releases/latest"><img src="https://img.shields.io/github/v/release/KKiiya/OpenJinx?label=release&color=blue" alt="Latest Release"></a>
  <img src="https://img.shields.io/badge/networks-OpenPak%20%7C%20Rustendo%20%7C%20Pando%20%7C%20LinkSol-purple" alt="Supported Networks">
  <img src="https://img.shields.io/badge/license-MIT-green" alt="License: MIT">
  <img src="https://img.shields.io/badge/platform-Windows%20%7C%20Linux%20%7C%20macOS-lightgrey" alt="Platforms">
</p>

---

## Overview

**OpenJinx** is a fork of the open-source Ryujinx Nintendo Switch emulator. It keeps the upstream
emulation core intact while adding built-in online support for multiple community Switch networks:

<table align="center">
  <tr>
    <td align="center" width="140">
      <a href="https://openpak.org">
        <img src="docs/assets/networks/openpak.png" alt="OpenPak" width="56" height="56"><br>
        <b>OpenPak</b>
      </a>
    </td>
    <td align="center" width="140">
      <a href="https://rustendo.network">
        <img src="docs/assets/networks/rustendo.png" alt="Rustendo" width="56" height="56"><br>
        <b>Rustendo</b>
      </a>
    </td>
    <td align="center" width="140">
      <a href="https://pandoproject.net">
        <img src="docs/assets/networks/pando.png" alt="Pando Project" width="56" height="56"><br>
        <b>Pando Project</b>
      </a>
    </td>
    <td align="center" width="140">
      <a href="https://linksol.doughston.dev">
        <img src="docs/assets/networks/linksol.png" alt="LinkSol" width="56" height="56"><br>
        <b>LinkSol</b>
      </a>
    </td>
  </tr>
</table>

No manual hosts-file edits, external proxies, or SSL bypass tools are required.

> This is an independent, non-commercial project. It is not affiliated with, endorsed by, or
> associated with Nintendo. "Nintendo Switch" and all game titles are trademarks of their respective
> owners. This project ships **no** Nintendo code, keys, or copyrighted assets: you must provide your
> own legally dumped games and system files, exactly as with upstream Ryujinx.

## Features

- **Multi-network switching.** Switch between OpenPak, Rustendo, Pando, and LinkSol directly in
  **Settings → Online** or from the account dialog. Accounts, friends, and data stay isolated per
  network, and switching is locked while a game is running.
- **Multi-account support.** Sign in to multiple accounts across networks with profile badges and a
  pre-launch account picker.
- **Friends, presence, live player counts, & cloud saves.** Manage friends and friend requests with
  avatars, see live online player counts on game cards, share in-game presence, and use cloud saves
  where supported by your chosen network.
- **qLaunch (HOME Menu) support.** Boot the Switch HOME Menu (up to Firmware 23.5.0) with
  per-network profiles, friends, and NXThemes support.
- **Built-in Post Printer.** Draw custom images in Splatoon 2/3 and Super Mario Maker 2 using a
  virtual touch pointer (leaving your PC mouse free), live preview with multiple dithering/threshold
  modes, and automatic pixel-level correction.
- **In-game Mii Editor.** Launches the Switch firmware Mii Editor directly inside games when
  firmware is installed.

## Getting started

1. Download the latest build for Windows, Linux, or macOS from
   **[Releases](https://github.com/KKiiya/OpenJinx/releases/latest)**.
2. Install your legally dumped Nintendo Switch keys and firmware just like upstream Ryujinx.
3. Open **Options → Settings → Online** (or click the account menu), select your preferred network,
   and sign in.
4. Launch a game or boot **qLaunch** from the menu.

## Notes & troubleshooting

- **qLaunch crashes on boot (`ServiceNotImplementedException`):** Make sure
  **Options → Settings → System → Ignore Missing Services** is enabled (older migrated `Config.json`
  files may have it turned off).
- **Custom themes after a firmware update:** Just like on a real Switch, remove and
  re-extract/re-install themes with NXThemes Installer whenever you upgrade firmware (e.g. 22.x →
  23.x).

## System requirements

To run comfortably, your PC should have at least:

- 8 GiB of RAM
- 6 CPU cores
- A GPU released within the last 10 years, supporting OpenGL 4.6 or Vulkan 1.4
- Windows 10 (20H1) or newer, a modern Linux distribution, or macOS Big Sur (Apple Silicon) or newer

Failing to meet these requirements may result in poor performance or crashes.

## Building

OpenJinx builds like upstream Ryujinx using the .NET SDK specified in `global.json`. See
[COMPILING.md](COMPILING.md) for full details:

```sh
git clone https://github.com/KKiiya/OpenJinx.git
cd OpenJinx
dotnet build src/Ryujinx/Ryujinx.csproj -c Release
```

## License

This fork and its additions are released under the **[MIT License](LICENSE.md)**.

It is derived from Ryujinx, which is licensed under the **[MIT License](LICENSE.txt)**; the upstream
license and copyright are retained in `LICENSE.txt`, as required. This project also makes use of code
from the libvpx (BSD) and ffmpeg (LGPLv3) projects. See
[distribution/legal/THIRDPARTY.md](distribution/legal/THIRDPARTY.md) for third-party notices.

## Support

OpenJinx is free. To support me as a developer, see [my GitHub profile](https://github.com/KKiiya).

## Credits

- **[Ryujinx](https://github.com/Ryubing/Ryujinx)**, originally created by **gdkchan** and continued by
  the Ryubing community: the emulation core.
- **OpenPak**, **Rustendo**, **Pando Project**, and **LinkSol**: the community online Switch
  networks supported by OpenJinx.
- [LibHac](https://github.com/Thealexbarney/LibHac): filesystem.
- AmiiboAPI: Amiibo emulation.
- [ldn_mitm](https://github.com/spacemeowx2/ldn_mitm): local-multiplayer mode.
- [ShellLink](https://github.com/securifybv/ShellLink): Windows shortcut generation.
