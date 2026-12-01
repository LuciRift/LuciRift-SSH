<p align="center">
  <img src="branding/png/logo-128.png" width="96" height="96" alt="LuciRift SSH logo">
</p>

<h1 align="center">LuciRift SSH</h1>

<p align="center">
  An open-source SSH client for Windows and Linux, built with WinUI 3 and Avalonia.<br>
  Save your Linux servers, connect in tabs, copy and paste like a normal terminal, and move files over SFTP.
</p>

---

## Features

- **Saved servers.** Name, IP or host, port, username, and an optional group and notes, kept in a local SQLite database.
- **Saved passwords, encrypted.** Each server's password (and key passphrase) is sealed with Windows DPAPI to your Windows account on this PC. It is never written to disk in clear and is never included in exports. Leave "Save the password" off to be asked each time.
- **Password or key login.** Password, keyboard-interactive, or an OpenSSH private key (ed25519, ECDSA, RSA) with an optional passphrase. "Key + password" tries the key first.
- **A real terminal.** [xterm.js](https://xtermjs.org) in WebView2, with `xterm-256color`, true colour, Unicode, resizing, a remote window title, and 10,000 lines of scrollback.
- **Copy and paste the way you expect:**

  | Action | Keys |
  |---|---|
  | Copy | `Ctrl+Shift+C`, `Ctrl+Insert`, or `Ctrl+C` when text is selected |
  | Paste | `Ctrl+V`, `Ctrl+Shift+V`, `Shift+Insert`, or middle-click |
  | Right-click | Copies the selection, or pastes when nothing is selected (switchable to a menu) |
  | Select all | `Ctrl+Shift+A` |
  | Open a link | `Ctrl` + click |

  `Ctrl+C` with nothing selected still sends an interrupt to the server. Pasting several lines asks first, which you can turn off. Copy-on-select is optional.
- **Tabs.** Open as many sessions as you like. Each tab keeps its scrollback while you switch, and each shows its state (connecting, connected, disconnected), with Reconnect when a connection drops.
- **SFTP browser.** Browse, upload (or drag and drop), download, create folders, rename and delete, beside the terminal.
- **Backup and restore.** Settings → Back up servers writes one `.lrssh` file with every server (name, address, port, username, group, notes, key path), its saved password and passphrase, and the trusted host keys. Passwords are included by default, and the whole file is then encrypted with AES-256-GCM under a backup password you choose (PBKDF2-SHA256, 600,000 iterations). Restore backup brings it all back on this PC or a new one: matching servers are updated, the rest are added, and nothing is deleted. A backup without passwords is plain JSON.
- **Host key checking.** Trust on first use with the SHA-256 fingerprint. If a server's key changes, the connection is stopped and you are warned. Trusted keys are listed under Known hosts.
- **No account, no telemetry.** Nothing leaves your PC except the SSH connections you open.

## Install

Download `LuciRiftSSH-win-Setup.exe` (or `LuciRiftSSH-win-arm64-Setup.exe` for ARM PCs) from the [latest release](https://github.com/LuciRift/LuciRift-SSH/releases/latest) and run it. It installs per user, with no administrator prompt and no prerequisites. Running a newer `Setup.exe` upgrades the existing install in place and keeps your servers.

Your data lives in `%LOCALAPPDATA%\LuciRift\SSH`.

### Linux (Zorin OS 18, Ubuntu 24.04 and derivatives)

Download `lucirift-ssh_<version>_amd64.deb` (or `_arm64.deb`) from the [latest release](https://github.com/LuciRift/LuciRift-SSH/releases/latest) and install it:

```bash
sudo apt install ./lucirift-ssh_<version>_amd64.deb
```

It appears in the app menu as LuciRift SSH, or run `lucirift-ssh`. It carries its own .NET runtime; apt pulls in WebKitGTK (for the terminal) and libsecret (for the keyring). Saved passwords are encrypted with a key kept in your login keyring (GNOME Keyring), the Linux counterpart of DPAPI. Your data lives in `~/.local/share/LuciRift/SSH`. A `.lrssh` backup made on Windows restores on Linux with its passwords, and the other way round.

## Build from source

You need Windows 10 1809 or later and the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
dotnet build LuciRift.SSH.slnx -c Debug -p:Platform=x64
dotnet test tests/LuciRift.SSH.Tests
```

Then run `src\LuciRift.SSH\bin\x64\Debug\net10.0-windows10.0.26100.0\LuciRift.SSH.exe`.

To build the installer locally (needs `dotnet tool install -g vpk`):

```powershell
pwsh ./build-installer.ps1 -Version 0.1.0
```

### Linux

You need the .NET 10 SDK (`sudo apt install dotnet-sdk-10.0`) and, to run it, WebKitGTK 4.1 and libsecret (both already on Zorin OS and Ubuntu desktops).

```bash
dotnet run --project src/LuciRift.SSH.Linux
./build-linux.sh 0.1.0          # builds publish/linux/lucirift-ssh_0.1.0_amd64.deb
```

The Linux app (`src/LuciRift.SSH.Linux`) compiles the models, services and view models straight from `src/LuciRift.SSH`, so there is one copy of that code. Only the UI (Avalonia) and the password sealing (`Services/SecretProtector.cs`, keyring instead of DPAPI) are Linux-specific.

Set `LUCIRIFT_SSH_DATA` to a folder to run against a separate database, which is useful for testing.

How releases are cut is described in [docs/RELEASING.md](docs/RELEASING.md).

## Project layout

| Path | What is there |
|---|---|
| `src/LuciRift.SSH/Services` | Database, DPAPI secret sealing, SSH session, SFTP, host-key policy |
| `src/LuciRift.SSH/ViewModels` | Hand-written MVVM: servers, sessions, SFTP, known hosts, settings |
| `src/LuciRift.SSH/Views` | Pages, the terminal control, and dialogs |
| `src/LuciRift.SSH/Themes` | Design tokens, typography, glass surfaces, control styles |
| `src/LuciRift.SSH/Assets/Terminal` | Vendored xterm.js and the page that bridges it to the app (shared by both builds) |
| `src/LuciRift.SSH.Linux` | The Linux app: Avalonia views, theme, terminal host, keyring-backed secret sealing |
| `tests/LuciRift.SSH.Tests` | xUnit tests for storage, encryption and host-key decisions |
| `branding/` | The logo as SVG, and the rendered PNGs |

## Security notes

- Saved passwords use DPAPI (`CurrentUser` scope, with app-specific entropy). Anyone who can run code as your Windows user can decrypt them, as with any app that remembers passwords without a master password. If that matters to you, leave "Save the password" off or use key login.
- Private keys are never copied: only their path is stored.
- The terminal page can load nothing but its own files, and nothing typed in a terminal is logged.

## License

MIT. See [LICENSE](LICENSE). Third-party components are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
