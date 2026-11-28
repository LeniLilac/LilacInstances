# Troubleshooting

First run this and read the `FAIL` lines:

```powershell
.\lilac-instances.exe doctor
```

Or click **Copy diagnostics** in the app and paste the result to whoever is helping.

## Setup says another RDP configuration owns this machine

Setup only runs on a PC where Remote Desktop is off, on port 3389, and `TermService` uses the stock `termsrv.dll`.

- Remote Desktop is on: Settings → System → Remote Desktop → off.
- RDP Wrapper, another TermWrap, or a custom listener is installed: uninstall it so `ServiceDll` is back to `%SystemRoot%\System32\termsrv.dll`.
- Port 33991 is in use: `netstat -ano | findstr 33991` shows which process.

## "Restart Windows once"

The listener didn't come up within 15 seconds of the TermService restart. Restart Windows, then click **Repair**.

## Open does nothing, asks for a password, or says the credential is missing

Click **Repair**. It rewrites each instance's password and both saved credentials. If mstsc still prompts, delete the `TERMSRV/127.0.0.x` entries in Credential Manager and Repair again.

## Black screen, or an app inside an instance freezes

Windows stops drawing a session whose window is minimized. Keep the viewport window open (it can be small or behind other windows). Smart sizing is on, so resizing the window scales the desktop.

## Instances stopped connecting after a Windows update

Windows may have replaced `termsrv.dll`. Click **Repair**; it re-probes TermWrap against the new file. If `compatibility` fails in `doctor`, TermWrap 0.6 can't patch that build yet. **Remove all** restores normal Windows until a newer TermWrap is bundled.

## Cleanup incomplete or recovery required

A previous run stopped partway. Run **Repair** or **Remove all** again; both continue from the journal. The newest file in `%ProgramData%\LilacInstances\Logs` says which step failed.

## Start over

**Remove all**, then **Set up**. Removing deletes the instance accounts and everything saved inside them.
