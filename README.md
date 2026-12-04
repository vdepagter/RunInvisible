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

[Download](#download) · [Usage](#usage) · [Options](#launcher-options) · [Migrating from VBScript](#migrating-from-invisiblevbs--runinvisiblevbs) · [Building](#building-and-signing)

</div>

---

## Why

Nobody likes a command prompt popping up in their face, even if ever so briefly.

Yet that is exactly what happens when a scheduled task, logon script or shortcut starts `powershell.exe -WindowStyle Hidden`, or a `.bat` file. `powershell.exe` and `cmd.exe` are *console* programs, so Windows creates a console window for them **before** they get to read their arguments. `-WindowStyle Hidden` only hides it after the fact. The result: a black window flickers over whatever the user is doing and steals keyboard focus, half a sentence ends up nowhere, and the helpdesk gets a call about "something weird popping up".

`RunInvisible.exe` is a tiny *GUI-subsystem* launcher. Windows never creates a console for it, and it starts your script or program with `CREATE_NO_WINDOW`, so nothing appears at all.

### Inspiration

The idea comes from **`runInvisible.vbs` from Cisco ASA**: a few lines of VBScript that call `WScript.Shell.Run` with window style `0` so that scripts run without a visible window. The same trick has been copied into countless `invisible.vbs` files since.

VBScript is now deprecated on Windows 11 and Windows Server (Windows logs a `VBScriptDeprecationAlert`, event ID 4096, each time it runs) and is on its way to being removed. RunInvisible does the same job as a native, signed executable, and adds the things the VBScript never did: exit codes for Task Scheduler, correct argument quoting, and choosing between PowerShell 7 and Windows PowerShell.

## Features

- 🫥 **Truly invisible**: GUI-subsystem binary (`/target:winexe`) starting the child with `CreateNoWindow`, so no console host, no flash, no focus theft.
- 🔁 **Exit codes pass through**: waits for the child and returns its exit code, so Task Scheduler and RMM tools see real success or failure. `--no-wait` for fire-and-forget.
- 🧠 **Picks the right PowerShell**: prefers PowerShell 7 (`pwsh.exe`), honours `#Requires -PSEdition`/`-Version` in the script, and falls back to Windows PowerShell 5.1.
- 📜 **Runs scripts directly**: `.ps1` gets the PowerShell wrapper (`-NoProfile -ExecutionPolicy Bypass -File`), `.bat`/`.cmd` go through `cmd.exe /c`, anything else is started as-is.
- 🧷 **Arguments survive**: spaces, quotes and trailing backslashes are escaped by the `CommandLineToArgvW` rules.
- 🪶 **Zero dependencies**: one small exe, built with the C# compiler that is already in Windows. Runs on the .NET Framework 4.x that every supported Windows ships with.
- ✍️ **Code signed** with an Authenticode certificate and timestamp, so Windows shows a verified publisher instead of "Unknown publisher".

## Download

Grab `RunInvisible.exe` from the [latest release](https://github.com/vdepagter/RunInvisible/releases/latest). The release notes list its SHA-256 hash.

Check the signature before you deploy it:

```powershell
Get-AuthenticodeSignature .\RunInvisible.exe | Format-List Status, SignerCertificate, TimeStamperCertificate
```

`Status` should be `Valid`, signed by *Open Source Developer Valentijn de Pagter*.

> [!TIP]
> When RunInvisible runs as SYSTEM or elevated (scheduled tasks, RMM, Intune), put it in a folder only administrators can write to, such as `C:\Program Files\RunInvisible\`. A copy in a user-writable folder lets any user replace what runs elevated.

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

# A batch file
RunInvisible.exe "C:\Scripts\Cleanup.cmd" "arg 1" arg2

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

Options go **before** the target.

| Option | Aliases | What it does |
| :--- | :--- | :--- |
| `--wait` *(default)* | `-wait`, `/wait` | Wait for the child and return its exit code. |
| `--no-wait` | `-nowait`, `/nowait` | Start the child and exit at once with code `0`. |
| `--pwsh` | `-pwsh` | Run `.ps1` scripts with PowerShell 7+ (`pwsh.exe`). |
| `--powershell` | `-powershell`, `--winps`, `-winps` | Run `.ps1` scripts with Windows PowerShell 5.1 (`powershell.exe`). |

## Targets

| Target | Started as | Working directory |
| :--- | :--- | :--- |
| `.ps1` | `<pwsh or powershell>.exe -ExecutionPolicy Bypass -NoProfile -File "<script>" [arguments]` | The script's folder |
| `.bat`, `.cmd` | `cmd.exe /c ""<script>" [arguments]"` | The script's folder |
| `.exe` or other, given by path | Directly, with the arguments | The program's folder |
| Program name only (e.g. `robocopy.exe`) | Directly, found on `PATH` | The caller's working directory |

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
| `0` | With `--no-wait`: the child was started. |
| `1` | No target given. |
| `2` | Windows did not start the process. |
| `99` | Unexpected error; details are appended to `runInvisible-error.log` next to the exe (when that folder is writable). |

## Things to know

- **No prompts.** There is no console to type in. A script that calls `Read-Host`, `pause` or a tool that asks `[Y/N]` waits forever. Use `-Force`, `-Confirm:$false`, `-NonInteractive` or parameters instead.
- **No outer redirection.** `RunInvisible.exe script.ps1 > out.txt` does not capture anything, because the target is started directly, not by a shell. Log inside the script (`Start-Transcript`, `Out-File`), or run `RunInvisible.exe cmd.exe /c "script.cmd > out.txt 2>&1"`.
- **No elevation.** The child gets the same rights as the caller; RunInvisible cannot get past UAC. For a scheduled task that needs admin rights, tick *Run with highest privileges*.
- **GUI windows still show.** Only the console is hidden. A message box, form or browser the script opens appears as usual.
- **Command-line length.** Windows limits a command line to 32,767 characters (8,191 through `cmd.exe`). Pass file paths, not data.

## Migrating from `invisible.vbs` / `runInvisible.vbs`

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
