<p align="center">
  <img src="src/Ryujinx/Assets/UIImages/Logo_OpenJinx.png" alt="OpenJinx" width="128">
</p>

<h1 align="center">OpenJinx</h1>

<p align="center">
  <b>A Ryujinx fork with built-in online support for OpenPak, Rustendo, Pando Project, and LinkSol.</b>
</p>

<p align="center">
  <img src="https://img.shields.io/badge/based%20on-Ryujinx-blue" alt="Based on Ryujinx">
  <img src="https://img.shields.io/badge/networks-OpenPak%20%7C%20Rustendo%20%7C%20Pando%20%7C%20LinkSol-purple" alt="Supported Networks">
  <img src="https://img.shields.io/badge/license-MIT-green" alt="License: MIT">
  <img src="https://img.shields.io/badge/platform-Windows%20%7C%20Linux%20%7C%20macOS-lightgrey" alt="Platforms">
</p>

---

## Overview

**OpenJinx** is a fork of the open-source Ryujinx Nintendo
Switch emulator. It keeps the upstream emulation core intact while adding built-in online support
for multiple community Switch networks:

- **OpenPak** (`openpak.org`)
- **Rustendo** (`rustendo.network`)
- **Pando Project** (`pandoproject.net`)
- **LinkSol** (`linksol.doughston.dev`)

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
- **In-game Mii Editor.** Launches the Switch firmware Mii Editor directly inside games when
  firmware is installed.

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
git clone <this-repository>
cd OpenJinx
dotnet build src/Ryujinx/Ryujinx.csproj -c Release
```

## License

This fork and its additions are released under the **[MIT License](LICENSE.md)**.

It is derived from Ryujinx, which is licensed under the **[MIT License](LICENSE.txt)**; the upstream
license and copyright are retained in `LICENSE.txt`, as required. This project also makes use of code
from the libvpx (BSD) and ffmpeg (LGPLv3) projects. See
[distribution/legal/THIRDPARTY.md](distribution/legal/THIRDPARTY.md) for third-party notices.

## Credits

- **[Ryujinx](https://github.com/Ryubing/Ryujinx)**, originally created by **gdkchan** and continued by
  the Ryubing community: the emulation core.
- **OpenPak**, **Rustendo**, **Pando Project**, and **LinkSol**: the community online Switch
  networks supported by OpenJinx.
- [LibHac](https://github.com/Thealexbarney/LibHac): filesystem.
- AmiiboAPI: Amiibo emulation.
- [ldn_mitm](https://github.com/spacemeowx2/ldn_mitm): local-multiplayer mode.
- [ShellLink](https://github.com/securifybv/ShellLink): Windows shortcut generation.
