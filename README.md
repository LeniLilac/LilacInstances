# Lilac Instances

Run several separate Windows desktops on one PC. Each **instance** is its own standard Windows account with its own desktop, apps, logins and settings, opened in a normal Remote Desktop window that only connects to this PC. Handy for running multiple Roblox accounts (or anything else that wants one copy per user) side by side.

Made for personal use with friends. No warranty, use at your own risk.

## How it works

- **Set up** turns on Windows' Remote Desktop listener on port `33991` and wraps it with [TermWrap](https://github.com/llccd/TermWrap) so several desktops can be signed in at the same time (normal Windows Pro/Home only allows one).
- Firewall rules block that port for everything except connections from this PC, so nothing is exposed to your network.
- Each instance gets a Windows account (`LilacInstance1`, `LilacInstance2`, …) and its own loopback address (`127.0.0.2`, `127.0.0.3`, …). The password is random and stored in your Credential Manager, so **Open** signs in without asking.
- **Remove all** deletes the instance accounts and restores every Windows setting it changed from a journal saved before setup.

## Use it

1. Download the zip from Releases (or build it, below), unzip anywhere, run `LilacInstances.exe`.
2. Click **Set up** and accept the Windows admin prompt. Remote Desktop restarts, which takes up to a minute.
3. Click **Open** on Instance 1. Sign in to whatever you need inside it (Roblox needs to be installed and signed in separately in every instance).
4. **New instance** for more (up to 16). Pick a desktop size per instance from the list next to **Open**.

Keep an instance's window open (not minimized) while something inside it needs to draw on screen. Closing the window leaves the instance running; **Sign out** ends it (click the instance's card to expand it; **Remove** is there too).

After a big Windows update, click **Repair** (a warning at the top of the window offers it when needed; it is also on the **System** page). If something is off, open **System**, copy the **Diagnostics** and paste them to whoever is helping you (a person or an AI agent).

The app follows Windows' light or dark mode and accent colour.

### Won't set up?

Setup refuses to touch a PC where Remote Desktop is already enabled, uses a custom port, or another RDP wrapper (RDP Wrapper, TermWrap from somewhere else, …) is installed. Turn those off first. See [docs/TROUBLESHOOTING.md](docs/TROUBLESHOOTING.md).

## Command line

`lilac-instances.exe` sits next to the app and does everything the window does, with `--json` output for scripts and agents:

```powershell
.\lilac-instances.exe doctor
```

```powershell
.\lilac-instances.exe status --json
```

Run `lilac-instances.exe help` for all commands.

## Let an AI agent use an instance

Agents such as Claude and Codex can see an instance's screen and use its mouse and keyboard, while your own desktop, mouse and keyboard stay yours.

1. On the app's **Agent control** page, turn on the instance. It is off for every instance until you do, and its card says **agents allowed** while it is on.
2. Add the MCP server to your agent, then restart the agent. The **Agent control** page has these commands with your own path filled in, ready to copy.

Claude Code:

```powershell
claude mcp add --scope user lilac-instances -- "C:\LilacInstances\lilac-instances.exe" mcp
```

Codex:

```powershell
codex mcp add lilac-instances -- "C:\LilacInstances\lilac-instances.exe" mcp
```

Any other MCP client works too: it is a stdio server, command `lilac-instances.exe`, argument `mcp`.

| Tool | What it does |
| --- | --- |
| `list_instances` | Which instances exist, are open, and allow agents |
| `open_instance` | Opens an instance's window |
| `screenshot` | The instance's screen, optionally with a coordinate grid or an enlarged region |
| `act` | Runs a list of steps in one call: clicks, drags, scrolling, held keys, typing, pasting, camera turns, starting and focusing programs, waiting for the picture to settle or change, screenshots and bursts |

An agent can use anything signed in inside that instance, so only allow it where that's fine. Keep the instance's window open and not minimized; it can sit behind other windows. Turning the switch off ends whatever an agent is doing there right away.

## Build

Needs the .NET 10 SDK on Windows x64.

```powershell
dotnet build LilacInstances.slnx
```

```powershell
dotnet test LilacInstances.slnx
```

```powershell
.\scripts\Publish.ps1
```

`Publish.ps1` writes a self-contained `dist\LilacInstances` folder and `dist\LilacInstances-win-x64.zip` that runs without .NET installed.

## Layout

| Path | What |
| --- | --- |
| `src/LilacInstances.App` | WPF window (`LilacInstances.exe`) |
| `src/LilacInstances.Cli` | `lilac-instances.exe` |
| `src/LilacInstances.Setup` | `LilacInstances.Setup.exe`, the only part that runs as admin |
| `src/LilacInstances.Control` | Small helper that runs inside an instance for agent control |
| `src/LilacInstances.Windows` | Accounts, credentials, TermService, firewall, certificates, doctor |
| `src/LilacInstances.Core` | Plain data contracts and validation |
| `third_party/termwrap/v0.6` | Pinned TermWrap + Zydis binaries (MIT), verified by hash |
| `docs/` | Architecture and troubleshooting |
| `AGENTS.md` | Instructions for coding agents working on or debugging this |

Split out of the deprecated LilacMacro project.
