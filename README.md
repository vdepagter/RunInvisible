<div align="center">

<img src="assets/logo-256.png" alt="RunInvisible logo" width="128" height="128">

# RunInvisible

**Run scripts and console programs on Windows without a console window flashing up. Not even briefly.**

[![Latest release](https://img.shields.io/github/v/release/vdepagter/RunInvisible?style=flat-square&color=4F46E5)](https://github.com/vdepagter/RunInvisible/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/vdepagter/RunInvisible/total?style=flat-square&color=06B6D4)](https://github.com/vdepagter/RunInvisible/releases)
[![Build](https://img.shields.io/github/actions/workflow/status/vdepagter/RunInvisible/build.yml?branch=main&style=flat-square)](https://github.com/vdepagter/RunInvisible/actions/workflows/build.yml)
[![License: MIT](https://img.shields.io/github/license/vdepagter/RunInvisible?style=flat-square)](LICENSE)
<br>
![Windows](https://img.shields.io/badge/Windows-7%20%E2%80%93%2011%20%7C%20Server-0078D4?style=flat-square&logo=windows&logoColor=white)
![.NET Framework](https://img.shields.io/badge/.NET%20Framework-4.x%20(in--box)-512BD4?style=flat-square&logo=dotnet&logoColor=white)
![Code signed](https://img.shields.io/badge/code%20signed-Certum-2EA44F?style=flat-square&logo=keepassxc&logoColor=white)
![Dependencies](https://img.shields.io/badge/dependencies-none-2EA44F?style=flat-square)

[Install](#install) · [Usage](#usage) · [Options](#launcher-options) · [Migrating from VBScript](#migrating-from-invisiblevbs) · [Building](#building-and-signing)

</div>

---

## Why

Nobody likes a command prompt popping up in their face, even if ever so briefly.

Yet that is exactly what happens when a scheduled task, logon script or shortcut starts `powershell.exe -WindowStyle Hidden`, or a `.bat` file. `powershell.exe` and `cmd.exe` are *console* programs, so Windows creates a console window for them **before** they get to read their arguments. `-WindowStyle Hidden` only hides it after the fact. The result: a black window flickers over whatever the user is doing and steals keyboard focus, half a sentence ends up nowhere, and the helpdesk gets a call about "something weird popping up".

`RunInvisible.exe` is a tiny *GUI-subsystem* launcher. Windows never creates a console for it, and it starts your script or program with `CREATE_NO_WINDOW`, so nothing appears at all.

### Inspiration

I first saw the trick in **Cisco ASDM**, whose launcher shortcut runs `wscript.exe invisible.vbs run.bat` so that starting ASDM doesn't flash a command prompt. `invisible.vbs` hands its argument to `WScript.Shell.Run` with window style `0` (hidden). Where those few lines first appeared is hard to say: the same script, usually called `invisible.vbs`, turns up in countless forum answers, gists and admin toolkits.

VBScript is now deprecated on Windows 11 and Windows Server (Windows logs a `VBScriptDeprecationAlert`, event ID 4096, each time it runs) and is on its way to being removed. RunInvisible does the same job as a native, signed executable, and adds the things the VBScript never did: exit codes for Task Scheduler, correct argument quoting, choosing between PowerShell 7 and Windows PowerShell, and output redirection.

## Features

- 🫥 **Truly invisible**: GUI-subsystem binary (`/target:winexe`) starting the child with `CREATE_NO_WINDOW`, so no console host, no flash, no focus theft.
- 🔁 **Exit codes pass through**: waits for the child and returns its exit code, so Task Scheduler and RMM tools see real success or failure. `--no-wait` for fire-and-forget.
- 🧠 **Picks the right PowerShell**: prefers PowerShell 7 (`pwsh.exe`), honours `#Requires -PSEdition`/`-Version` in the script, and falls back to Windows PowerShell 5.1.
- 🙅 **Never hangs on a prompt**: the child's input is `NUL` and scripts run with `-NonInteractive`, so `pause`, `set /p`, `Read-Host` or a `[Y/N]` question can't wait forever for a keyboard nobody can see. GUI prompts, such as Windows PowerShell's `Get-Credential` dialog or a message box, still show.
- 📜 **Runs scripts directly**: `.ps1`, `.bat` and `.cmd` get the right wrapper; anything else is started as-is.
- 🧷 **Arguments survive**: quoted the way the target parses them: `CommandLineToArgvW` rules for programs and PowerShell, cmd.exe rules for batch files (so `&`, `|` and friends stay text).
- 📝 **Output to a file**: `--stdout` / `--stderr` (and `--append`), even with `--no-wait`.
- 📦 **Installs itself**: `--install` puts it in Program Files and lists it in *Installed apps*; `--uninstall` removes it again.
- 🪶 **Zero dependencies**: one small exe, built with the C# compiler that is already in Windows. Runs on the .NET Framework 4.x that every supported Windows ships with.
- ✍️ **Code signed** with an Authenticode certificate and timestamp, so Windows shows a verified publisher instead of "Unknown publisher".

## Install

Grab `RunInvisible.exe` from the [latest release](https://github.com/vdepagter/RunInvisible/releases/latest) (the release notes list its SHA-256 hash) and check its signature:

```powershell
Get-AuthenticodeSignature .\RunInvisible.exe | Format-List Status, SignerCertificate, TimeStamperCertificate
```

`Status` should be `Valid`, signed by *Open Source Developer Valentijn …*.

Then either use it from wherever you like, or install it:

```powershell
.\RunInvisible.exe --install                 # C:\Program Files\RunInvisible (asks for admin rights)
.\RunInvisible.exe --install --scope user    # %LOCALAPPDATA%\Programs\RunInvisible, no admin rights
.\RunInvisible.exe --install --quiet         # no message box, for RMM / Intune / scripts
```

`--install` copies the exe, adds RunInvisible to *Settings > Apps > Installed apps* (and *Programs and Features*), and for `--scope machine` registers the `RunInvisible` event log source. Running it again upgrades in place, even while the installed copy is busy running a task. Uninstall from *Installed apps*, or:

```powershell
& "$env:ProgramFiles\RunInvisible\RunInvisible.exe" --uninstall
& "$env:LOCALAPPDATA\Programs\RunInvisible\RunInvisible.exe" --uninstall --scope user
```

A running program can't delete its own exe, so the uninstaller hands over to a temporary copy of itself that finishes the job. For `--scope machine` that copy is removed at the next restart; for `--scope user` it stays in `%TEMP%` until Windows cleans that up.

> [!IMPORTANT]
> When RunInvisible runs as SYSTEM or elevated (scheduled tasks, RMM, Intune), use the **machine** install, or another folder only administrators can write to. A copy in a user-writable folder (that includes `--scope user`) lets any program running as that user replace what later runs elevated.

## Usage

```text
RunInvisible.exe [launcher-options] <target> [arguments...]
```

```powershell
# A PowerShell script (prefers pwsh, waits, returns the script's exit code)
RunInvisible.exe "C:\Scripts\Backup.ps1"

# ...with parameters
RunInvisible.exe "C:\Scripts\Deploy.ps1" -Target "Production" -RetryCount 3 -Verbose

# Force Windows PowerShell 5.1 for an old script
RunInvisible.exe --powershell "C:\Scripts\Legacy.ps1"

# Fire and forget
RunInvisible.exe --no-wait "C:\Scripts\LongTask.ps1"

# Keep the output (stdout and stderr in one file, appended)
RunInvisible.exe --stdout "C:\Logs\nightly.log" --stderr "C:\Logs\nightly.log" --append "C:\Scripts\Nightly.ps1"

# A batch file, started in another folder
RunInvisible.exe --cwd "D:\Data" "C:\Scripts\Cleanup.cmd" "arg 1" arg2

# Any console program
RunInvisible.exe "C:\Tools\sync.exe" --quiet --all
```

### In a scheduled task

| Field | Value |
| :--- | :--- |
| Program/script | `C:\Program Files\RunInvisible\RunInvisible.exe` |
| Add arguments | `"C:\Scripts\MyTask.ps1" -Mode Nightly` |

Or with PowerShell:

```powershell
$action = New-ScheduledTaskAction -Execute 'C:\Program Files\RunInvisible\RunInvisible.exe' `
    -Argument '"C:\Scripts\MyTask.ps1" -Mode Nightly'
Register-ScheduledTask -TaskName 'My silent task' -Action $action `
    -Trigger (New-ScheduledTaskTrigger -AtLogOn)
```

## Launcher options

Options go **before** the target. Each can be written as `--name`, `-name` or `/name`; options with a value take it as the next argument or as `--name=value`.

| Option | What it does |
| :--- | :--- |
| `--wait` *(default)* | Wait for the child and return its exit code. |
| `--no-wait` | Start the child and exit at once with code `0`. Alias: `--nowait`. |
| `--pwsh` | Run `.ps1` scripts with PowerShell 7+ (`pwsh.exe`). |
| `--powershell` | Run `.ps1` scripts with Windows PowerShell 5.1 (`powershell.exe`). Alias: `--winps`. |
| `--cwd <folder>` | Start the child in this folder. Aliases: `--working-dir`, `--workdir`. |
| `--stdout <file>` | Write the child's standard output to a file. |
| `--stderr <file>` | Write the child's error output to a file. The same file as `--stdout` gets both, in order. |
| `--append` | Add to the `--stdout`/`--stderr` files instead of overwriting them. |
| `--console-input` | Give the child its hidden console as input instead of `NUL`, for batch files that sleep with `timeout` (see [Things to know](#things-to-know)). A prompt then waits forever. |
| `--install` | Install RunInvisible (see [Install](#install)). |
| `--uninstall` | Uninstall RunInvisible. |
| `--scope machine\|user` | For `--install`/`--uninstall`: all users in Program Files (default, needs admin rights), or the current user only. |
| `--quiet` | For `--install`/`--uninstall`: no message box. |

Paths in `--cwd`, `--stdout` and `--stderr` may contain environment variables (`%TEMP%\out.log`); relative paths are relative to the folder RunInvisible was started in.

## Targets

| Target | Started as | Working directory |
| :--- | :--- | :--- |
| `.ps1` | `<pwsh or powershell>.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "<script>" [arguments]` | The script's folder |
| `.bat`, `.cmd` | `cmd.exe /d /s /c ""<script>" [arguments]"` | The script's folder |
| `.exe` or other, given by path | Directly, with the arguments | The program's folder |
| Program name only (e.g. `robocopy.exe`) | Directly, found on `PATH` | The folder RunInvisible was started in |

`--cwd` overrides the working directory in every case. `cmd.exe /d` skips any AutoRun commands, so a batch file runs the same everywhere. Before a script runs in Windows PowerShell, PowerShell 7's module folders are taken out of `PSModulePath` (as PowerShell 7 does itself), so built-in modules still load when RunInvisible is started from PowerShell 7.

### How arguments are passed

- **Programs and PowerShell scripts** get the arguments quoted by the `CommandLineToArgvW` rules that C, C++, .NET and PowerShell use: spaces, embedded quotes (`x"y`) and trailing backslashes (`"C:\Folder\\"`) arrive intact.
- **Batch files** get them quoted by cmd.exe's rules, which don't know backslash escapes: an argument with spaces or any of `& | < > ^ ( ) , ; =` goes in double quotes, so cmd.exe treats those characters as text, and a double quote inside it is doubled (`x"y` arrives as `"x""y"`). This keeps an argument like `a&b` from running `b` as a command. One thing cmd.exe always does: `%NAME%` in an argument is replaced when `NAME` is a defined environment variable.
- **One string with the whole command line** (`RunInvisible.exe "C:\Tools\x.exe -a -b"`) is split after the program name and the rest is passed exactly as written.

## Which PowerShell runs a `.ps1`

```mermaid
flowchart TD
    A([.ps1 target]) --> B{--pwsh or --powershell<br/>on the command line?}
    B -- yes --> C[Use that engine]
    B -- no --> D{Directive in the first<br/>80 lines of the script?}
    D -- "#Requires -PSEdition Desktop<br/># Engine: powershell" --> E[powershell.exe<br/>Windows PowerShell 5.1]
    D -- "#Requires -PSEdition Core<br/>#Requires -Version 6+<br/># Engine: pwsh" --> F[pwsh.exe<br/>PowerShell 7+]
    D -- none --> G{pwsh.exe installed?}
    G -- yes --> F
    G -- no --> E
```

`pwsh.exe` is looked for on `PATH`, in `%ProgramFiles%\PowerShell\` and in `%LOCALAPPDATA%\Microsoft\PowerShell\`. The comment hint accepts `# Engine:`, `# Runner:` or `# PowerShell:` followed by `pwsh`, or by `powershell`, `winps` or `desktop`.

## Exit codes

| Code | Meaning |
| :--- | :--- |
| *child's code* | With `--wait` (the default): whatever the script or program returned. |
| `0` | With `--no-wait`: the child was started. `--install`/`--uninstall`: done. |
| `1` | Usage error: no target, an unknown option, or an option without its value. |
| `2` | Windows could not start the program (not found, access denied, ...). |
| `3` | The `--cwd` folder doesn't exist. |
| `4` | A `--stdout`/`--stderr` file could not be opened. |
| `5` | `--install`/`--uninstall` failed. |
| `1223` | The admin rights prompt for `--install`/`--uninstall` was declined. |
| `99` | Unexpected error. |

Every error is also written to the **Application event log**, source `RunInvisible`, as event `1000 + exit code` (1001, 1002, ...). The entry names the program or script but **not its arguments**, which may hold secrets and the Application log is readable by every user. After a `--scope machine` install the text shows normally; without it, Event Viewer first says the description can't be found and then shows the text.

## Things to know

- **Console prompts don't wait.** Nobody can type into a hidden console, so the child's standard input is `NUL`: a batch file's `pause` or `set /p`, or a program asking `[Y/N]`, reads end-of-input and carries on (or exits) instead of waiting forever. `.ps1` scripts also run with `-NonInteractive`, so `Read-Host` and PowerShell 7's `Get-Credential` fail. GUI prompts aren't affected: Windows PowerShell's `Get-Credential` dialog, message boxes and forms show as usual. Better still, use `-Force`, `-Confirm:$false` or parameters.
- **`timeout` doesn't wait either.** With input from `NUL`, a batch file's `timeout /t 10` (with or without `/nobreak`) stops at once with *Input redirection is not supported*, and `choice /t` picks its default at once. Sleep with `ping -n 11 127.0.0.1 >nul` or `powershell -NoProfile -Command Start-Sleep 10` instead, or start the batch file with `--console-input` (then a `pause` waits forever again).
- **Redirect with options, not `>`.** `RunInvisible.exe script.ps1 > out.txt` doesn't capture anything, because RunInvisible has no console output of its own. Use `--stdout`/`--stderr`. The child writes straight to the file, so it keeps working with `--no-wait`.
- **No elevation.** The child gets the same rights as the caller; RunInvisible cannot get past UAC. For a scheduled task that needs admin rights, tick *Run with highest privileges*.
- **GUI windows still show.** Only the console is hidden. A message box, form or browser the script opens appears as usual.
- **Command-line length.** Windows limits a whole command line to 32,767 characters, and longer ones never reach RunInvisible: Windows refuses to start it. RunInvisible adds the PowerShell or cmd.exe wrapper and full paths, so the limit for your arguments is a little lower (and 8,191 characters through `cmd.exe`). Pass file paths, not data.

## Migrating from `invisible.vbs`

| | Before | After |
| :--- | :--- | :--- |
| Program/script | `wscript.exe` | `C:\Program Files\RunInvisible\RunInvisible.exe` |
| Arguments | `"C:\Scripts\invisible.vbs" "C:\Scripts\MyTask.ps1"` | `"C:\Scripts\MyTask.ps1"` |

The VBScript usually called `Run ..., 0, False` (don't wait). RunInvisible waits by default so the task's result is the script's result; add `--no-wait` before the target for the old behaviour.

## Building and signing

Everything needed is already in Windows:

```powershell
.\build.ps1          # writes bin\RunInvisible.exe
.\build.ps1 -Sign    # also signs (SHA-256 + RFC 3161 timestamp) and verifies
```

`build.ps1` calls `%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`. Signing uses `signtool.exe` from the Windows SDK and the code-signing certificate in `Cert:\CurrentUser\My` (pass `-Thumbprint` when there is more than one). The logo and `src\RunInvisible.ico` are rendered from [`assets/logo.svg`](assets/logo.svg) by `tools\Render-Logo.py` (headless Edge and Pillow).

## Contributing

Issues and pull requests are welcome. Please keep it dependency-free and buildable with the in-box `csc.exe` (C# 5).

## Star history

<a href="https://star-history.com/#vdepagter/RunInvisible&Date">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="https://api.star-history.com/svg?repos=vdepagter/RunInvisible&type=Date&theme=dark">
    <img alt="Star history chart" src="https://api.star-history.com/svg?repos=vdepagter/RunInvisible&type=Date">
  </picture>
</a>

## License

[MIT](LICENSE) © 2026 Valentijn de Pagter
