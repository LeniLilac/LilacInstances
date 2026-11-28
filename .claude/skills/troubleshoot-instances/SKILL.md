---
name: troubleshoot-instances
description: Diagnose a Lilac Instances install on this Windows PC (setup failing, an instance won't open, broken after a Windows update). Runs the read-only doctor, reads the checks and logs, and proposes the fix.
---

# Troubleshoot Lilac Instances

1. Find the CLI: `lilac-instances.exe` sits next to `LilacInstances.exe` (a release folder, `dist\LilacInstances`, or `src\LilacInstances.App\bin\<Config>\net10.0-windows10.0.19041.0`).
2. Run `lilac-instances.exe doctor --json` and read it in the order given in `AGENTS.md` under "Debugging a user's machine". Earlier failures explain later ones.
3. If the setup log tail in the report is cut off, run `lilac-instances.exe logs 1` for the whole file.
4. Map `status.status_code` to a fix with the table in `AGENTS.md`.
5. Mutating commands (`repair`, `setup`, `add`, `remove`, `remove-all`, `signout`) show a UAC prompt and change Windows. Say which one you want to run and why, and wait for the user to agree. `remove` and `remove-all` delete accounts and their files.
6. After a fix, run `doctor` again and report what changed.

Never edit Terminal Server registry keys, `ServiceDll`, the firewall rules, or `provisioning.json` by hand.
