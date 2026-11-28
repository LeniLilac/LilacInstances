# Architecture

## Processes

| Executable | Runs as | Job |
| --- | --- | --- |
| `LilacInstances.exe` | the owner, normal | Window: status, buttons, opens `mstsc` |
| `lilac-instances.exe` | the owner, normal | Same features as a CLI, plus `doctor`/`logs`/`paths` |
| `LilacInstances.Setup.exe` | admin (UAC, `requireAdministrator` manifest) | The only thing that changes Windows |

The app and CLI start the helper with `runas` and one allowlisted verb (`install`, `repair`, `remove`, `add`, `remove-profile <id>`, `signout-profile <id>`), wait for it, then re-read `status.json`. The helper communicates only through `status.json`, the journal, and its log file.

## What setup changes

Machine-wide, all recorded in `provisioning.json` first:

- `HKLM\SYSTEM\CurrentControlSet\Control\Terminal Server\fDenyTSConnections = 0`
- `...\WinStations\RDP-Tcp`: `PortNumber = 33991`, NLA on (`UserAuthentication = 1`, `SecurityLayer = 2`), clipboard/drive/COM/LPT/PnP/audio-capture redirection off
- `HKLM\SYSTEM\CurrentControlSet\Services\TermService\Parameters\ServiceDll` = `C:\Program Files\LilacInstances\termwrap\v0.6\x64\TermWrap.dll` (originally `%SystemRoot%\System32\termsrv.dll`)
- Two inbound firewall block rules on port 33991 for every remote address except `127.0.0.1`
- The `Remote Desktop` certificate store baseline (broken self-signed certs are replaced; the originals are restored on removal)

Per instance:

- Local account `LilacInstanceN`, standard user, member of Remote Desktop Users, random 48-character password that never expires
- Credential Manager (owner's vault): `LilacInstances/InstanceSecret/instance-N` (generic) and `TERMSRV/127.0.0.(N+1)` (what mstsc uses)
- HKCU policy written into the instance's own hive (`InstanceProfilePolicy`): notifications off, consumer content off, black desktop, hidden icons, no OOBE privacy page, no Edge first run

## TermWrap

TermWrap is a `ServiceDll` shim that loads the real `termsrv.dll` and patches it in memory to allow concurrent sessions. Its offsets come from a built-in scanner, so it keeps working on new Windows builds until Microsoft changes the code it looks for.

Before changing anything, setup runs TermWrap's `ServiceMain` in a throwaway `rundll32.exe` under a debugger and reads the scanner's debug output (`TermWrapNativePreflight`). Any "not found" for a required patch fails setup; the redirection-related ones are advisory because those features are off anyway (`TermWrapDiagnosticPolicy`). A passing result is cached by OS build plus both binaries' SHA-256.

The bundled payload is verified against `payload.json`, then copied to Program Files so only an admin can replace the DLL TermService loads. A loaded DLL can't be overwritten, so an identical existing copy is reused.

## Addressing

Instance N is reached at `127.0.0.(N+1):33991`. Every loopback address reaches the same listener; the distinct addresses only give each instance its own `TERMSRV/<ip>` credential so mstsc signs in as the right account without a prompt.

## State machine

`Absent → Installing → Ready | Degraded | RecoveryRequired`, `Ready → Degraded | Removing`, `Removing → Absent | RecoveryRequired`. If the status says Installing/Removing but no helper process is running, readers report `setup-interrupted` (see `LocalSessionValidation.ReconcileInterruptedOperation`).

## Removal

`remove` signs out and deletes every instance (account, profile folder, credentials), removes the firewall rules, restores the recorded registry values and restarts TermService if setup had touched it, restores the certificate baseline, deletes the installed payload, then verifies all of it (`LocalSessionCleanupVerifier`). Any leftover keeps the journal and sets `cleanup-incomplete` so it can be retried.

If the registry matches neither the managed values nor the recorded originals, something else changed RDP, and removal stops with `rdp-ownership-conflict` instead of overwriting it.
