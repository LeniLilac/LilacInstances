# Troubleshooting

First run this and read the `FAIL` lines:

```powershell
.\lilac-instances.exe doctor
```

Or open the app's **System** page, click **Copy** next to **Diagnostics** and paste the result to whoever is helping. **Repair**, the logs and **Remove all** are on that page too.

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

## Agent control fails, or its screenshots are black or frozen

- "isn't open": click **Open** on the instance. Windows only draws an instance, and only accepts input for it, while its window is connected. Keep the window un-minimized; behind other windows is fine.
- "Windows refused the input": an admin (UAC) window is in front inside the instance. Close it by hand.
- "The pointer won't stay where it is put": a game has locked the mouse. Use `look` or `moverel`, or turn its mouse lock off.
- "was not created by Lilac Instances": something else made `%ProgramData%\LilacInstances\Control`. Check what is in it, delete the folder and try again.
- The agent doesn't list the tools: the app may have moved since you registered it. Copy the command from the **Agent control** page again, run it, then restart the agent.
- Anything else: turn agent control off and on again on the **Agent control** page; that restarts the helper.

## Instances stopped connecting after a Windows update

Windows may have replaced `termsrv.dll`. Click **Repair**; it re-probes TermWrap against the new file. If `compatibility` fails in `doctor`, TermWrap 0.6 can't patch that build yet. **Remove all** restores normal Windows until a newer TermWrap is bundled.

## Cleanup incomplete or recovery required

A previous run stopped partway. Run **Repair** or **Remove all** again; both continue from the journal. The newest file in `%ProgramData%\LilacInstances\Logs` says which step failed.

## Start over

**Remove all**, then **Set up**. Removing deletes the instance accounts and everything saved inside them.

## Instance audio is delayed, or all audio on the PC went silent

Instance audio plays through the RDP window (`audiomode:i:0`) with RDP's default quality and network detection. Apps inside the instance, such as Discord streaming a video, capture it in sync. What you hear locally through the RDP window has a short delay; that is RDP's own buffering.

Tested settings to avoid:

- `audiomode:i:1` ("play on the remote computer"). It plays with no delay at first, but a second session rendering to the same device stalls that device: every app, including the main desktop, goes silent while still "playing". If that happens, run `Restart-Service Audiosrv -Force` as admin, then reload the app that was playing.
- `audioqualitymode:i:2` with `connection type:i:6` and `networkautodetect:i:0`. Audio captured inside the instance (a Discord stream) lags behind the video.
