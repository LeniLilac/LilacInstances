<div align="center">

<img src="docs/images/icon.png" width="112" alt="Lilac Instances icon">

# Lilac Instances

### Run multiple Windows desktops on one PC at the same time

[**Download for Windows**](https://github.com/LeniLilac/LilacInstances/releases/latest/download/LilacInstances-win-x64.zip) · [All releases](https://github.com/LeniLilac/LilacInstances/releases) · [Troubleshooting](docs/TROUBLESHOOTING.md)

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/instances-dark.png">
  <img src="docs/images/instances-light.png" width="840" alt="Lilac Instances running multiple Windows desktops on one PC: three instances with their desktop size and an Open button. Instance 2 is expanded to show agent control, its Windows account, Sign out and Remove.">
</picture>

</div>

Lilac Instances is a free Windows 11 app that runs several Windows accounts at once, side by side. Each **instance** is its own account with its own desktop, apps, logins and settings, and opens in a normal Remote Desktop (RDP) window that only connects to this PC. No virtual machines and no second computer.

Use it to run multiple Roblox accounts at the same time, to open any app that only allows one copy per user, or to give an AI agent a desktop of its own.

- **Up to 16 instances**, each with its own desktop size.
- **No passwords to type.** They are random, kept in your Credential Manager and filled in for you.
- **Local only.** Firewall rules block everything except this PC.
- **AI agents can use an instance** without touching your own mouse, keyboard or screen, if you allow it.
- **Fully reversible.** One button deletes the accounts and puts your Remote Desktop settings back.

Made for personal use with friends. No warranty, use at your own risk.

## Download and set up

You need 64-bit Windows 11. Windows 10 (version 2004 or later) may work too, but the app is made for Windows 11.

1. [Download the zip](https://github.com/LeniLilac/LilacInstances/releases/latest/download/LilacInstances-win-x64.zip), unzip it anywhere and run `LilacInstances.exe`. The app isn't code-signed, so Windows may warn you the first time: choose **More info**, then **Run anyway**.
2. Click **Set up** and accept the Windows admin prompt. Remote Desktop restarts, which takes up to a minute.
3. Click **Open** on Instance 1 and sign in to whatever you need inside it. Every instance starts empty, so Roblox, for example, has to be installed and signed in separately in each one.
4. Click **New instance** for more, and pick a desktop size from the list next to **Open**.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/setup-dark.png">
  <img src="docs/images/setup-light.png" width="840" alt="The first-run page, listing what setup changes before you click Set up.">
</picture>

> [!IMPORTANT]
> Don't minimize an instance's window while something inside needs to keep drawing. Windows stops drawing minimized desktops. Leaving it behind other windows is fine.

Closing an instance's window leaves it running, and **Open** brings it back. To end it, click its card to expand it and choose **Sign out**. **Remove** is there too, and deletes the account and its files.

### Won't set up?

Setup refuses to touch a PC where Remote Desktop is already on, uses a custom port, or has another RDP wrapper installed (RDP Wrapper, TermWrap from somewhere else, …). Turn those off first. [Troubleshooting](docs/TROUBLESHOOTING.md) has the details.

## When something breaks

A big Windows update can stop instances from opening. The app then shows a warning with a **Repair** button at the top of the window.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/system-dark.png">
  <img src="docs/images/system-light.png" width="840" alt="The System page: status, network access and Windows version, then Repair, Diagnostics and Logs.">
</picture>

Everything for fixing problems is on the **System** page. If Repair doesn't help, copy the **Diagnostics** and paste them to whoever is helping you, a person or an AI agent.

## Let an AI agent use an instance

Agents such as Claude and Codex can see an instance's screen and use its mouse and keyboard, while your own desktop stays yours.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/agents-dark.png">
  <img src="docs/images/agents-light.png" width="840" alt="The Agent control page: a switch for each instance, and the setup commands for Claude Code and Codex.">
</picture>

1. On the **Agent control** page, turn on the instance. It is off for every instance until you do.
2. On the same page, copy the command for your agent and run it in a terminal. It already has your own path in it, and looks like this:

   Claude Code:

   ```powershell
   claude mcp add --scope user lilac-instances -- "C:\LilacInstances\lilac-instances.exe" mcp
   ```

   Codex:

   ```powershell
   codex mcp add lilac-instances -- "C:\LilacInstances\lilac-instances.exe" mcp
   ```

3. Restart the agent.

Any other MCP client works too: it is a stdio server, command `lilac-instances.exe`, argument `mcp`.

| Tool | What it does |
| --- | --- |
| `list_instances` | Which instances exist, are open, and allow agents |
| `open_instance` | Opens an instance's window |
| `screenshot` | The instance's screen, optionally with a coordinate grid or an enlarged region |
| `act` | Runs a list of steps in one call: clicks, drags, scrolling, held keys, typing, pasting, camera turns, starting and focusing programs, waiting for the picture to settle or change, screenshots and bursts |

> [!WARNING]
> An agent can use anything signed in inside that instance, so only allow it where that's fine. Turning the switch off ends whatever an agent is doing there right away.

## How it works

- **Set up** turns on Windows' Remote Desktop listener on port `33991` and wraps it with [TermWrap](https://github.com/llccd/TermWrap), so several desktops can be signed in at the same time. Windows normally allows one.
- Firewall rules block that port for everything except connections from this PC, so nothing is exposed to your network.
- Each instance gets a standard Windows account (`LilacInstance1`, `LilacInstance2`, …) and its own loopback address (`127.0.0.2`, `127.0.0.3`, …).
- **Remove all** deletes the instance accounts and restores every Windows setting from a journal saved before setup changed anything.

[Architecture](docs/ARCHITECTURE.md) explains all of it, including every setting that setup changes.

## Command line

`lilac-instances.exe` sits next to the app and does everything the window does, with `--json` output for scripts and agents:

```powershell
.\lilac-instances.exe status
```

```powershell
.\lilac-instances.exe doctor
```

Run `lilac-instances.exe help` for all commands.

## FAQ

### Can I run multiple Roblox accounts at the same time?

Yes, one per instance. Install Roblox and sign in once inside each instance, then keep their windows open and not minimized.

### Is this a virtual machine?

No. Every instance is a normal Windows account on the Windows you already have, signed in at the same time as yours. There is no second Windows to install, and all instances share your PC's processor, memory and graphics card.

### Can other people connect to my PC through it?

Not over the network. Firewall rules block the Remote Desktop port for everything except this PC.

### How do I uninstall it?

Click **Remove all** on the **System** page, then delete the app's folder. Removing deletes the instance accounts with everything saved in them, and restores your original Remote Desktop settings.

## Build it yourself

Needs the .NET 10 SDK on 64-bit Windows.

```powershell
dotnet build LilacInstances.slnx
```

```powershell
dotnet test LilacInstances.slnx
```

```powershell
.\scripts\Publish.ps1
```

`Publish.ps1` writes a self-contained `dist\LilacInstances` folder and `dist\LilacInstances-win-x64.zip` that run without .NET installed.

| Path | What |
| --- | --- |
| `src/LilacInstances.App` | The window (`LilacInstances.exe`, WPF) |
| `src/LilacInstances.Cli` | The command line and MCP server (`lilac-instances.exe`) |
| `src/LilacInstances.Setup` | `LilacInstances.Setup.exe`, the only part that runs as admin |
| `src/LilacInstances.Control` | Small helper that runs inside an instance for agent control |
| `src/LilacInstances.Windows` | Accounts, credentials, TermService, firewall, certificates, doctor |
| `src/LilacInstances.Core` | Plain data contracts and validation |
| `third_party/termwrap/v0.6` | Pinned TermWrap + Zydis binaries (MIT), verified by hash |
| `docs/` | Architecture, troubleshooting and the pictures above |
| `AGENTS.md` | Instructions for coding agents working on or debugging this |

Split out of the deprecated LilacMacro project.
