# ChromiumTsfPatch

[中文说明](README.zh-CN.md)

A small Windows tool that works around a Chromium bug: after a Remote Desktop connection or
session switch, Chrome, Edge, VS Code and other Chromium / Electron programs stop accepting
keyboard and mouse input while a Chinese, Japanese or Korean IME is active.

Upstream issue: https://issues.chromium.org/issues/328859185

![Management window](docs/screenshot.png)

## Symptoms

- You connect to your PC over RDP (or come back to the physical console after an RDP session).
- A Chromium-based window looks alive, but typing does nothing and clicks are ignored.
- Switching to another window and back releases the keystrokes you typed, then it hangs again.
  It can take many attempts before the window recovers; restarting the program always helps.
- Native programs such as Notepad are fine.
- It only happens with an IME (Microsoft Pinyin, Microsoft IME, ...) as the active input method.

## Download and use

Get `ChromiumTsfPatch.exe` from the [Releases](../../releases) page and double-click it.
That is all: nothing is installed, and no administrator rights are needed.

- It patches for as long as it runs. Closing the window keeps it running in the notification
  area; click the icon to open the window again, right-click it to exit.
- The list shows the Chromium processes it found and whether each one is patched.
  A program appears in the list about half a minute after it starts.
- It does not start by itself. Start it again after you sign in, or put a shortcut with the
  `/hidden` argument (starts straight into the notification area) in your Startup folder.
- The window follows the Windows display language (English, Japanese, Chinese).
- Version 1.0.0 installed a copy and a logon entry; this version removes those when it starts.

The executable is not code-signed, so SmartScreen may ask for confirmation, and antivirus
software may object to a program that writes into other processes.

## What it does

`TSFTextStore::RequestLock` in Chromium (`ui/base/ime/win/tsf_text_store.cc`) starts with:

```cpp
// If the text input type has already switched to NONE in the text input
// client, then do nothing. See crbug.com/1483978.
if (text_input_client_->GetTextInputType() == ui::TEXT_INPUT_TYPE_NONE) {
  return E_FAIL;
}
```

When an RDP connection takes over the session, Windows restarts `ctfmon.exe`, and TSF then asks
every text store in the program for a read/write lock again. If no text field has focus at that
moment, the request hits this early return. After that TSF never asks for a read/write lock for
that window again, so the IME's edits cannot be applied, the pending key event never completes,
and Windows withholds all further keyboard and mouse input from the window.

This tool replaces the conditional jump of that check with NOPs **in the memory of running
processes**, so the lock is granted. Nothing on disk is modified. A restarted program is
unpatched again, which is why the tool stays in the notification area and patches new
processes (it looks every 5 seconds).

The analysis behind this, with debugger logs, is in the comment on the upstream issue.

## Safety

- The code is located by a machine-code pattern that must match **exactly once** in the module
  (`chrome.dll`, `msedge.dll`, or the main executable of an Electron app). Otherwise nothing is touched.
- Before writing, the bytes around the patch site in the process must be identical to the file
  on disk. Otherwise nothing is touched.
- Only 64-bit processes of the current session are considered. Programs running as
  administrator cannot be opened and are skipped.
- When a program update changes that code so the pattern no longer matches, the tool simply
  stops patching that program.

The check being bypassed was added for a reason (a re-entrant `RequestLock` while Chromium
cancels a composition, crbug.com/1483978). A later Chromium change handles that re-entrancy
separately, and no problem showed up in testing, but this is a workaround, not a fix.
Use it at your own risk and stop using it once Chromium ships a real fix.

## Tested

Windows 10 22H2 with Microsoft Pinyin: Chrome 158.0.8127.38 and VS Code 1.148.0 (Chromium 150)
hang without the patch and accept input with it, across the same RDP session switch.
Edge and the Copilot app (`msedge.dll`) match the pattern and get patched, but were not verified
separately. Other Electron apps should work if the pattern matches; they show up in the list if it does.

## Build

Run `.\build.ps1`. It uses the C# compiler that ships with .NET Framework 4.x on every
Windows 10/11 machine, so no SDK is needed. The result is `dist\ChromiumTsfPatch.exe`.

- `src\ChromiumTsfPatch.cs`: locating and applying the patch (`Patcher`), finding processes (`Scanner`).
- `src\App.cs`: the patch loop (`Watcher`), the window and tray icon (`MainForm`), UI text (`L`).

## License

MIT. Not affiliated with Google or Microsoft.
