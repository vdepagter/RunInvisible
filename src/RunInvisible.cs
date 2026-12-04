// RunInvisible.cs
// https://github.com/vdepagter/RunInvisible
//
// A lightweight, zero-dependency Windows GUI application to launch programs,
// PowerShell scripts, and batch files completely hidden without console flashes
// or focus disruptions.
//
// Inspired by the invisible.vbs launcher of Cisco ASDM; a native successor that is free
// of VBScript deprecation warnings.
//
// - Windows GUI subsystem (/target:winexe): Windows never creates a console for it,
//   and the child is started with CREATE_NO_WINDOW, so nothing flashes or steals focus.
// - .ps1 runs with PowerShell 7 (pwsh.exe) or Windows PowerShell, chosen from the
//   command line, the script's #Requires or '# Engine:' line, or what is installed.
// - .bat / .cmd run through cmd.exe, with arguments quoted for cmd.exe.
// - Waits and returns the child's exit code (--no-wait to fire and forget).
// - Optional working directory (--cwd) and output redirection (--stdout / --stderr).
// - The child's standard input is NUL, so a console prompt nobody can see ends instead of
//   waiting forever (--console-input to give it the hidden console's input instead).
// - --install / --uninstall into Program Files (or the user profile), listed in
//   Programs and Features.
// - Errors go to the Application event log (source "RunInvisible"), without arguments.
//
// Compilation: see build.ps1 (uses the csc.exe that ships with Windows; C# 5).
//
// MIT License, Copyright (c) 2026 Valentijn de Pagter

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

[assembly: AssemblyTitle("RunInvisible")]
[assembly: AssemblyDescription("Runs programs and scripts without a console window")]
[assembly: AssemblyProduct("RunInvisible")]
[assembly: AssemblyCompany("Valentijn de Pagter")]
[assembly: AssemblyCopyright("Copyright (c) 2026 Valentijn de Pagter, MIT License")]
[assembly: AssemblyVersion(RunInvisible.Program.Version + ".0")]
[assembly: AssemblyFileVersion(RunInvisible.Program.Version + ".0")]
[assembly: AssemblyInformationalVersion(RunInvisible.Program.Version)]
[assembly: ComVisible(false)]

namespace RunInvisible
{
    enum PowerShellPreference
    {
        Auto,
        ForcePwsh,
        ForceWinPowerShell
    }

    sealed class Options
    {
        public bool Wait = true;
        public PowerShellPreference PowerShell = PowerShellPreference.Auto;
        public string WorkingDirectory;
        public string StdOut;
        public string StdErr;
        public bool Append;
        public bool ConsoleInput;
        public bool Install;
        public bool Uninstall;
        public string Scope = "machine";
        public bool Quiet;
        public int AfterPid;
    }

    static class ExitCodes
    {
        public const int Usage = 1;
        public const int StartFailed = 2;
        public const int WorkingDirectory = 3;
        public const int OutputFile = 4;
        public const int InstallFailed = 5;
        public const int Cancelled = 1223;   // ERROR_CANCELLED: the UAC prompt was declined
        public const int Unexpected = 99;
    }

    sealed class LaunchException : Exception
    {
        public readonly int ExitCode;
        public LaunchException(int exitCode, string message) : base(message) { ExitCode = exitCode; }
    }

    static class Program
    {
        public const string Version = "1.1.0";
        public const string Name = "RunInvisible";
        public const string Url = "https://github.com/vdepagter/RunInvisible";

        [STAThread]
        static int Main(string[] rawArgs)
        {
            try
            {
                return Run(rawArgs ?? new string[0]);
            }
            catch (LaunchException ex)
            {
                EventLogWriter.Error(1000 + ex.ExitCode, ex.Message);
                return ex.ExitCode;
            }
            catch (Exception ex)
            {
                EventLogWriter.Error(1000 + ExitCodes.Unexpected, "Unexpected error: " + ex);
                return ExitCodes.Unexpected;
            }
        }

        static int Run(string[] rawArgs)
        {
            Options o = new Options();
            int i = 0;

            // Launcher options come first; the first argument that isn't one is the target.
            while (i < rawArgs.Length)
            {
                string a = rawArgs[i];
                string name, value;
                if (!TryParseOption(a, out name, out value)) break;

                switch (name)
                {
                    case "wait": o.Wait = true; break;
                    case "no-wait":
                    case "nowait": o.Wait = false; break;
                    case "pwsh": o.PowerShell = PowerShellPreference.ForcePwsh; break;
                    case "powershell":
                    case "winps": o.PowerShell = PowerShellPreference.ForceWinPowerShell; break;
                    case "append": o.Append = true; break;
                    case "console-input": o.ConsoleInput = true; break;
                    case "install": o.Install = true; break;
                    case "uninstall": o.Uninstall = true; break;
                    case "quiet": o.Quiet = true; break;
                    case "cwd":
                    case "workdir":
                    case "working-dir": o.WorkingDirectory = TakeValue(rawArgs, ref i, a, value); break;
                    case "stdout": o.StdOut = TakeValue(rawArgs, ref i, a, value); break;
                    case "stderr": o.StdErr = TakeValue(rawArgs, ref i, a, value); break;
                    case "scope": o.Scope = TakeValue(rawArgs, ref i, a, value).ToLowerInvariant(); break;
                    case "after-pid":
                        string pid = TakeValue(rawArgs, ref i, a, value);
                        if (!int.TryParse(pid, NumberStyles.None, CultureInfo.InvariantCulture, out o.AfterPid))
                            throw new LaunchException(ExitCodes.Usage, "Invalid process id: " + pid);
                        break;
                    default:
                        if (a.StartsWith("--", StringComparison.Ordinal))
                            throw new LaunchException(ExitCodes.Usage, "Unknown option: " + a);
                        name = null;
                        break;
                }
                if (name == null) break;
                i++;
            }

            if (o.Install || o.Uninstall)
            {
                if (o.Install && o.Uninstall)
                    throw new LaunchException(ExitCodes.Usage, "Use --install or --uninstall, not both.");
                if (i < rawArgs.Length)
                    throw new LaunchException(ExitCodes.Usage, "--install and --uninstall take no program or script.");
                return Installer.Run(o, rawArgs);
            }

            if (i >= rawArgs.Length)
                throw new LaunchException(ExitCodes.Usage, "No program or script given.");

            string target = rawArgs[i++];
            List<string> args = new List<string>();
            for (; i < rawArgs.Length; i++) args.Add(rawArgs[i]);

            // A single string holding the whole command line: "C:\x\tool.exe -a -b"
            string rawArgString = null;
            if (args.Count == 0 && !File.Exists(target) && target.IndexOf(' ') >= 0)
            {
                string[] parts = SplitFirstToken(target);
                target = parts[0];
                rawArgString = parts[1];
            }

            string exe, commandArgs, workingDir = null;

            if (target.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase))
            {
                string script = Path.GetFullPath(target);
                workingDir = Path.GetDirectoryName(script);
                PowerShellPreference pref = o.PowerShell == PowerShellPreference.Auto
                    ? DetectScriptPowerShellPreference(script)
                    : o.PowerShell;

                exe = ResolvePowerShellExe(pref);
                // -NonInteractive: a console prompt (Read-Host, PowerShell 7's Get-Credential) can't
                // be answered in a console nobody sees and would wait forever. GUI prompts still show.
                commandArgs = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File " + Quote(script);
                if (Path.GetFileName(exe).Equals("powershell.exe", StringComparison.OrdinalIgnoreCase))
                {
                    RemovePowerShell7ModulePaths();
                }
                string rest = rawArgString ?? JoinArgs(args, false);
                if (rest.Length > 0) commandArgs += " " + rest;
            }
            else if (target.EndsWith(".bat", StringComparison.OrdinalIgnoreCase) ||
                     target.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase))
            {
                string script = Path.GetFullPath(target);
                workingDir = Path.GetDirectoryName(script);
                // /d: skip AutoRun commands; /s /c "...": cmd.exe strips exactly the outer quotes.
                string rest = rawArgString ?? JoinArgs(args, true);
                exe = Path.Combine(Environment.SystemDirectory, "cmd.exe");
                commandArgs = "/d /s /c \"" + Quote(script) + (rest.Length > 0 ? " " + rest : "") + "\"";
            }
            else
            {
                exe = target;
                commandArgs = rawArgString ?? JoinArgs(args, false);
                try
                {
                    if (File.Exists(target)) workingDir = Path.GetDirectoryName(Path.GetFullPath(target));
                }
                catch {}
            }

            if (!string.IsNullOrEmpty(o.WorkingDirectory))
            {
                workingDir = Path.GetFullPath(Environment.ExpandEnvironmentVariables(o.WorkingDirectory));
                if (!Directory.Exists(workingDir))
                    throw new LaunchException(ExitCodes.WorkingDirectory, "Working directory not found: " + workingDir);
            }
            else if (string.IsNullOrEmpty(workingDir) || !Directory.Exists(workingDir))
            {
                workingDir = Environment.CurrentDirectory;
            }

            return NativeLauncher.Start(exe, commandArgs, workingDir,
                FullPathOrNull(o.StdOut), FullPathOrNull(o.StdErr), o.Append, o.ConsoleInput, o.Wait, target);
        }

        // --name, --name=value, -name and /name. Returns false for anything that doesn't look like an option.
        static bool TryParseOption(string a, out string name, out string value)
        {
            name = null;
            value = null;
            if (string.IsNullOrEmpty(a)) return false;

            string body;
            if (a.StartsWith("--", StringComparison.Ordinal)) body = a.Substring(2);
            else if (a[0] == '-' || a[0] == '/') body = a.Substring(1);
            else return false;
            if (body.Length == 0) return false;

            int eq = body.IndexOf('=');
            if (eq > 0)
            {
                value = body.Substring(eq + 1);
                body = body.Substring(0, eq);
            }
            name = body.ToLowerInvariant();
            return true;
        }

        static string TakeValue(string[] args, ref int i, string option, string inlineValue)
        {
            if (inlineValue != null) return inlineValue;
            if (i + 1 >= args.Length) throw new LaunchException(ExitCodes.Usage, option + " needs a value.");
            return args[++i];
        }

        static string FullPathOrNull(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            return Path.GetFullPath(Environment.ExpandEnvironmentVariables(path));
        }

        internal static string Quote(string s)
        {
            return "\"" + s + "\"";
        }

        static string JoinArgs(List<string> args, bool forCmd)
        {
            StringBuilder sb = new StringBuilder();
            foreach (string a in args)
            {
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(forCmd ? EscapeForCmd(a) : EscapeArgument(a));
            }
            return sb.ToString();
        }

        // Started from PowerShell 7, RunInvisible inherits a PSModulePath that lists PowerShell 7's
        // module folders first. Windows PowerShell then loads PowerShell 7's versions of built-in
        // modules and fails ("module could not be loaded"). Drop those folders before starting it,
        // as PowerShell 7 itself does when it starts powershell.exe.
        static void RemovePowerShell7ModulePaths()
        {
            string value = Environment.GetEnvironmentVariable("PSModulePath");
            if (string.IsNullOrEmpty(value)) return;
            Regex ps7 = new Regex(@"(^|\\)PowerShell\\(\d+(\.\d+)*\\)?Modules\\?$", RegexOptions.IgnoreCase);
            List<string> keep = new List<string>();
            foreach (string entry in value.Split(';'))
            {
                if (entry.Trim().Length > 0 && !ps7.IsMatch(entry.Trim())) keep.Add(entry);
            }
            Environment.SetEnvironmentVariable("PSModulePath", string.Join(";", keep.ToArray()));
        }

        static PowerShellPreference DetectScriptPowerShellPreference(string scriptPath)
        {
            if (!File.Exists(scriptPath))
            {
                return PowerShellPreference.Auto;
            }

            try
            {
                using (StreamReader reader = new StreamReader(scriptPath))
                {
                    string line;
                    int count = 0;
                    while ((line = reader.ReadLine()) != null && count < 80)
                    {
                        count++;
                        string trimmed = line.Trim();
                        if (string.IsNullOrEmpty(trimmed)) continue;

                        if (trimmed.StartsWith("#Requires", StringComparison.OrdinalIgnoreCase))
                        {
                            if (trimmed.IndexOf("Desktop", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                return PowerShellPreference.ForceWinPowerShell;
                            }

                            if (trimmed.IndexOf("Core", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                return PowerShellPreference.ForcePwsh;
                            }

                            Match m = Regex.Match(trimmed, @"-Version\s+([0-9]+(?:\.[0-9]+)?)", RegexOptions.IgnoreCase);
                            if (m.Success)
                            {
                                double ver;
                                if (double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out ver) && ver >= 6.0)
                                {
                                    return PowerShellPreference.ForcePwsh;
                                }
                            }
                        }

                        // Comment hints: '# Engine: pwsh', '# Runner: powershell'
                        if (trimmed.StartsWith("#", StringComparison.Ordinal))
                        {
                            if (Regex.IsMatch(trimmed, @"#\s*(?:engine|runner|powershell)\s*:\s*pwsh", RegexOptions.IgnoreCase))
                            {
                                return PowerShellPreference.ForcePwsh;
                            }
                            if (Regex.IsMatch(trimmed, @"#\s*(?:engine|runner|powershell)\s*:\s*(?:powershell|winps|desktop)", RegexOptions.IgnoreCase))
                            {
                                return PowerShellPreference.ForceWinPowerShell;
                            }
                        }
                    }
                }
            }
            catch {}

            return PowerShellPreference.Auto;
        }

        static string ResolvePowerShellExe(PowerShellPreference pref)
        {
            string pwshPath = FindExecutableInPath("pwsh.exe") ?? FindPwshKnownLocations();
            string winPsPath = FindExecutableInPath("powershell.exe") ?? FindWindowsPowerShellKnownLocations();

            if (pref == PowerShellPreference.ForcePwsh)
            {
                return pwshPath ?? "pwsh.exe";
            }

            if (pref == PowerShellPreference.ForceWinPowerShell)
            {
                return winPsPath ?? "powershell.exe";
            }

            return pwshPath ?? winPsPath ?? "powershell.exe";
        }

        static string FindPwshKnownLocations()
        {
            try
            {
                string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                if (!string.IsNullOrEmpty(programFiles))
                {
                    string p7 = Path.Combine(programFiles, "PowerShell\\7\\pwsh.exe");
                    if (File.Exists(p7)) return p7;

                    string pDir = Path.Combine(programFiles, "PowerShell");
                    if (Directory.Exists(pDir))
                    {
                        string[] files = Directory.GetFiles(pDir, "pwsh.exe", SearchOption.AllDirectories);
                        if (files.Length > 0)
                        {
                            Array.Sort(files);
                            return files[files.Length - 1];
                        }
                    }
                }

                string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrEmpty(localApp))
                {
                    string userPwsh = Path.Combine(localApp, "Microsoft\\PowerShell\\pwsh.exe");
                    if (File.Exists(userPwsh)) return userPwsh;
                }
            }
            catch {}

            return null;
        }

        static string FindWindowsPowerShellKnownLocations()
        {
            string ps = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell\\v1.0\\powershell.exe");
            return File.Exists(ps) ? ps : null;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint SearchPathW(string lpPath, string lpFileName, string lpExtension, uint nBufferLength, StringBuilder lpBuffer, out IntPtr lpFilePart);

        static string FindExecutableInPath(string exeName)
        {
            try
            {
                StringBuilder sb = new StringBuilder(1024);
                IntPtr filePart;
                uint len = SearchPathW(null, exeName, ".exe", (uint)sb.Capacity, sb, out filePart);
                if (len > 0 && len < sb.Capacity)
                {
                    string found = sb.ToString();
                    if (File.Exists(found)) return found;
                }
            }
            catch {}

            return null;
        }

        // Quoting for programs that split their command line the CommandLineToArgvW way
        // (C/C++/.NET programs, pwsh.exe, powershell.exe).
        internal static string EscapeArgument(string arg)
        {
            if (string.IsNullOrEmpty(arg)) return "\"\"";
            if (arg.IndexOfAny(new char[] { ' ', '\t', '"' }) < 0)
            {
                return arg;
            }

            StringBuilder sb = new StringBuilder();
            sb.Append('"');
            int backslashes = 0;
            foreach (char c in arg)
            {
                if (c == '\\')
                {
                    backslashes++;
                }
                else if (c == '"')
                {
                    sb.Append('\\', backslashes * 2 + 1);
                    sb.Append('"');
                    backslashes = 0;
                }
                else
                {
                    sb.Append('\\', backslashes);
                    backslashes = 0;
                    sb.Append(c);
                }
            }
            sb.Append('\\', backslashes * 2);
            sb.Append('"');
            return sb.ToString();
        }

        // Quoting for cmd.exe and batch files. cmd.exe doesn't know backslash escapes: an
        // argument with spaces or any of & | < > ^ ( ) , ; = goes in double quotes, so cmd.exe
        // treats those characters as text, and a double quote inside it is doubled, which keeps
        // the quotes balanced. (cmd.exe still expands %NAME% when NAME is a defined variable.)
        static string EscapeForCmd(string arg)
        {
            if (string.IsNullOrEmpty(arg)) return "\"\"";
            bool needsQuotes = false;
            foreach (char c in arg)
            {
                if (char.IsWhiteSpace(c) || "&|<>^(),;=\"".IndexOf(c) >= 0)
                {
                    needsQuotes = true;
                    break;
                }
            }
            return needsQuotes ? "\"" + arg.Replace("\"", "\"\"") + "\"" : arg;
        }

        static string[] SplitFirstToken(string text)
        {
            int i = 0;
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;

            string token;
            string remainder = "";

            if (i < text.Length && text[i] == '"')
            {
                int end = text.IndexOf('"', i + 1);
                if (end < 0)
                {
                    token = text.Substring(i + 1);
                }
                else
                {
                    token = text.Substring(i + 1, end - i - 1);
                    remainder = text.Substring(end + 1).TrimStart();
                }
            }
            else
            {
                int start = i;
                while (i < text.Length && !char.IsWhiteSpace(text[i])) i++;
                token = text.Substring(start, i - start);
                remainder = text.Substring(i).TrimStart();
            }

            return new string[] { token, remainder };
        }
    }

    // Starts the child with CreateProcess, so output redirection can hand it file handles directly.
    // Those keep working with --no-wait, after RunInvisible itself has exited.
    static class NativeLauncher
    {
        const uint CREATE_NO_WINDOW = 0x08000000;
        const int STARTF_USESTDHANDLES = 0x00000100;
        const uint INFINITE = 0xFFFFFFFF;
        const uint GENERIC_READ = 0x80000000;
        const uint GENERIC_WRITE = 0x40000000;
        const uint FILE_APPEND_DATA = 0x0004;
        const uint SYNCHRONIZE = 0x00100000;
        const uint FILE_SHARE_READ_WRITE = 0x0003;
        const uint CREATE_ALWAYS = 2;
        const uint OPEN_EXISTING = 3;
        const uint OPEN_ALWAYS = 4;
        static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct STARTUPINFO
        {
            public int cb;
            public string lpReserved;
            public string lpDesktop;
            public string lpTitle;
            public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
            public short wShowWindow, cbReserved2;
            public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct PROCESS_INFORMATION
        {
            public IntPtr hProcess, hThread;
            public int dwProcessId, dwThreadId;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct SECURITY_ATTRIBUTES
        {
            public int nLength;
            public IntPtr lpSecurityDescriptor;
            public int bInheritHandle;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CreateProcessW(string lpApplicationName, StringBuilder lpCommandLine,
            IntPtr lpProcessAttributes, IntPtr lpThreadAttributes, bool bInheritHandles, uint dwCreationFlags,
            IntPtr lpEnvironment, string lpCurrentDirectory, ref STARTUPINFO lpStartupInfo,
            out PROCESS_INFORMATION lpProcessInformation);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode,
            ref SECURITY_ATTRIBUTES lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes,
            IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool CloseHandle(IntPtr hObject);

        public static int Start(string exe, string args, string workingDir, string stdOut, string stdErr,
            bool append, bool consoleInput, bool wait, string targetForMessages)
        {
            bool redirect = stdOut != null || stdErr != null;
            // Without STARTF_USESTDHANDLES the child reads its hidden console: only for --console-input.
            bool useStdHandles = redirect || !consoleInput;
            List<IntPtr> handles = new List<IntPtr>();
            try
            {
                STARTUPINFO si = new STARTUPINFO();
                si.cb = Marshal.SizeOf(typeof(STARTUPINFO));

                if (useStdHandles)
                {
                    // Standard input is NUL: nobody can type into the hidden console, so a prompt
                    // (pause, set /p, [Y/N]) reads end-of-input and the child goes on or exits
                    // instead of waiting forever. A NULL handle makes the child use its console:
                    // that is --console-input, and the output streams when they aren't redirected.
                    si.dwFlags = STARTF_USESTDHANDLES;
                    si.hStdInput = consoleInput ? IntPtr.Zero : Open(handles, "NUL", GENERIC_READ, OPEN_EXISTING);
                    if (redirect)
                    {
                        si.hStdOutput = stdOut != null ? OpenOutput(handles, stdOut, append) : Open(handles, "NUL", GENERIC_WRITE, OPEN_EXISTING);
                        if (stdErr == null)
                            si.hStdError = Open(handles, "NUL", GENERIC_WRITE, OPEN_EXISTING);
                        else if (stdOut != null && string.Equals(stdOut, stdErr, StringComparison.OrdinalIgnoreCase))
                            si.hStdError = si.hStdOutput;
                        else
                            si.hStdError = OpenOutput(handles, stdErr, append);
                    }
                }

                string exePart = exe.StartsWith("\"", StringComparison.Ordinal) ? exe : Program.Quote(exe);
                StringBuilder commandLine = new StringBuilder(args.Length > 0 ? exePart + " " + args : exePart);

                PROCESS_INFORMATION pi;
                if (!CreateProcessW(null, commandLine, IntPtr.Zero, IntPtr.Zero, useStdHandles, CREATE_NO_WINDOW,
                        IntPtr.Zero, workingDir, ref si, out pi))
                {
                    int err = Marshal.GetLastWin32Error();
                    throw new LaunchException(ExitCodes.StartFailed,
                        "Could not start " + exe + " (for " + targetForMessages + "): " + new Win32Exception(err).Message);
                }

                try
                {
                    if (!wait) return 0;
                    WaitForSingleObject(pi.hProcess, INFINITE);
                    uint code;
                    return GetExitCodeProcess(pi.hProcess, out code) ? unchecked((int)code) : ExitCodes.Unexpected;
                }
                finally
                {
                    CloseHandle(pi.hThread);
                    CloseHandle(pi.hProcess);
                }
            }
            finally
            {
                foreach (IntPtr h in handles) CloseHandle(h);
            }
        }

        static IntPtr OpenOutput(List<IntPtr> handles, string path, bool append)
        {
            return append
                ? Open(handles, path, FILE_APPEND_DATA | SYNCHRONIZE, OPEN_ALWAYS)
                : Open(handles, path, GENERIC_WRITE, CREATE_ALWAYS);
        }

        static IntPtr Open(List<IntPtr> handles, string path, uint access, uint disposition)
        {
            SECURITY_ATTRIBUTES sa = new SECURITY_ATTRIBUTES();
            sa.nLength = Marshal.SizeOf(typeof(SECURITY_ATTRIBUTES));
            sa.bInheritHandle = 1;
            IntPtr h = CreateFileW(path, access, FILE_SHARE_READ_WRITE, ref sa, disposition, 0, IntPtr.Zero);
            if (h == INVALID_HANDLE_VALUE)
            {
                int err = Marshal.GetLastWin32Error();
                throw new LaunchException(ExitCodes.OutputFile, "Could not open " + path + ": " + new Win32Exception(err).Message);
            }
            handles.Add(h);
            return h;
        }
    }

    // Writes to the Application event log. Works without a registered source too (Event Viewer
    // then says the description can't be found, and shows the text below that); --install
    // --scope machine registers the source so the text shows normally.
    static class EventLogWriter
    {
        const ushort EVENTLOG_ERROR_TYPE = 1;
        const ushort EVENTLOG_INFORMATION_TYPE = 4;

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr RegisterEventSourceW(string lpUNCServerName, string lpSourceName);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool ReportEventW(IntPtr hEventLog, ushort wType, ushort wCategory, uint dwEventID,
            IntPtr lpUserSid, ushort wNumStrings, uint dwDataSize, string[] lpStrings, IntPtr lpRawData);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool DeregisterEventSource(IntPtr hEventLog);

        public static void Error(int eventId, string message) { Write(EVENTLOG_ERROR_TYPE, eventId, message); }
        public static void Info(int eventId, string message) { Write(EVENTLOG_INFORMATION_TYPE, eventId, message); }

        static void Write(ushort type, int eventId, string message)
        {
            try
            {
                if (message.Length > 30000) message = message.Substring(0, 30000);
                IntPtr h = RegisterEventSourceW(null, Program.Name);
                if (h == IntPtr.Zero) return;
                try
                {
                    ReportEventW(h, type, 0, (uint)eventId, IntPtr.Zero, 1, 0, new string[] { message }, IntPtr.Zero);
                }
                finally
                {
                    DeregisterEventSource(h);
                }
            }
            catch {}
        }
    }

    static class Installer
    {
        const string UninstallKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + Program.Name;
        const string EventSourceKeyPath = @"SYSTEM\CurrentControlSet\Services\EventLog\Application\" + Program.Name;
        const int EventInstalled = 1;
        const int EventUninstalled = 2;
        const uint MOVEFILE_DELAY_UNTIL_REBOOT = 0x4;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool MoveFileExW(string lpExistingFileName, string lpNewFileName, uint dwFlags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int MessageBoxW(IntPtr hWnd, string lpText, string lpCaption, uint uType);

        public static int Run(Options o, string[] rawArgs)
        {
            bool machine;
            if (o.Scope == "machine" || o.Scope == "allusers") machine = true;
            else if (o.Scope == "user" || o.Scope == "currentuser") machine = false;
            else throw new LaunchException(ExitCodes.Usage, "--scope must be machine or user, not " + o.Scope + ".");

            if (machine && !IsAdministrator())
                return RelaunchElevated(rawArgs);

            string dir = machine
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Program.Name)
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs\\" + Program.Name);
            string self = Assembly.GetExecutingAssembly().Location;

            try
            {
                return o.Install ? Install(o, machine, dir, self) : Uninstall(o, machine, dir, self);
            }
            catch (Exception ex)
            {
                if (ex is LaunchException) throw;
                string what = o.Install ? "Installing" : "Uninstalling";
                Notify(o, what + " " + Program.Name + " failed: " + ex.Message, true);
                throw new LaunchException(ExitCodes.InstallFailed, what + " " + Program.Name + " failed: " + ex);
            }
        }

        static int Install(Options o, bool machine, string dir, string self)
        {
            string target = Path.Combine(dir, Program.Name + ".exe");
            Directory.CreateDirectory(dir);
            bool reboot = false;

            if (!SamePath(self, target))
            {
                try
                {
                    File.Copy(self, target, true);
                }
                catch (IOException)
                {
                    // The installed copy is running (a scheduled task, say). A running exe can be
                    // renamed, so move it aside and put the new one in its place.
                    string old = target + "." + DateTime.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + ".old";
                    File.Move(target, old);
                    File.Copy(self, target);
                    if (!TryRemove(old, machine)) reboot = true;
                }
            }

            RegistryKey root = machine ? RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64) : Registry.CurrentUser;
            using (RegistryKey key = root.CreateSubKey(UninstallKeyPath))
            {
                string uninstall = Program.Quote(target) + " --uninstall --scope " + (machine ? "machine" : "user");
                key.SetValue("DisplayName", Program.Name);
                key.SetValue("DisplayVersion", Program.Version);
                key.SetValue("Publisher", "Valentijn de Pagter");
                key.SetValue("Comments", "Runs programs and scripts without a console window");
                key.SetValue("DisplayIcon", target + ",0");
                key.SetValue("InstallLocation", dir);
                key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
                key.SetValue("UninstallString", uninstall);
                key.SetValue("QuietUninstallString", uninstall + " --quiet");
                key.SetValue("URLInfoAbout", Program.Url);
                key.SetValue("HelpLink", Program.Url);
                key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                key.SetValue("EstimatedSize", (int)Math.Ceiling(new FileInfo(target).Length / 1024.0), RegistryValueKind.DWord);
            }

            if (machine) RegisterEventSource();

            string message = Program.Name + " " + Program.Version + " is installed in " + dir + "."
                + (reboot ? " The previous version is removed at the next restart." : "");
            EventLogWriter.Info(EventInstalled, message);
            Notify(o, message, false);
            return 0;
        }

        static int Uninstall(Options o, bool machine, string dir, string self)
        {
            string target = Path.Combine(dir, Program.Name + ".exe");

            // Run from the installed copy (Programs and Features does that): a running exe can't
            // be deleted, so a copy outside the install folder finishes the job once this one exits.
            if (o.AfterPid == 0 && File.Exists(target) && SamePath(self, target))
            {
                string tempDir = machine
                    ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp")
                    : Path.GetTempPath();
                string helper = Path.Combine(tempDir, Program.Name + "-uninstall-" + Guid.NewGuid().ToString("N") + ".exe");
                File.Copy(self, helper);
                ProcessStartInfo psi = new ProcessStartInfo(helper,
                    "--uninstall --scope " + (machine ? "machine" : "user") + (o.Quiet ? " --quiet" : "")
                    + " --after-pid " + Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture));
                psi.UseShellExecute = false;
                psi.WorkingDirectory = tempDir;
                using (Process.Start(psi)) {}
                return 0;
            }

            if (o.AfterPid != 0)
            {
                try
                {
                    using (Process parent = Process.GetProcessById(o.AfterPid)) parent.WaitForExit(60000);
                }
                catch (ArgumentException) {}   // already gone
            }

            EventLogWriter.Info(EventUninstalled, Program.Name + " " + Program.Version + " is uninstalled from " + dir + ".");

            bool reboot = false;
            if (Directory.Exists(dir))
            {
                foreach (string file in Directory.GetFiles(dir, Program.Name + ".exe*"))
                {
                    if (!TryRemove(file, machine)) reboot = true;
                }
                if (Directory.GetFileSystemEntries(dir).Length == 0)
                {
                    Directory.Delete(dir, false);
                }
                else if (reboot && machine)
                {
                    MoveFileExW(dir, null, MOVEFILE_DELAY_UNTIL_REBOOT);
                }
            }

            RegistryKey root = machine ? RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64) : Registry.CurrentUser;
            root.DeleteSubKeyTree(UninstallKeyPath, false);
            if (machine)
            {
                RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).DeleteSubKeyTree(EventSourceKeyPath, false);
            }

            // The helper copy can't delete itself; as administrator it is removed at the next restart.
            if (o.AfterPid != 0 && machine) MoveFileExW(self, null, MOVEFILE_DELAY_UNTIL_REBOOT);

            Notify(o, Program.Name + " is uninstalled."
                + (reboot ? (machine ? " Files still in use are removed at the next restart." : " Some files in " + dir + " were in use and are left behind.") : ""),
                false);
            return reboot && !machine ? ExitCodes.InstallFailed : 0;
        }

        static void RegisterEventSource()
        {
            string framework = Environment.Is64BitOperatingSystem ? "Framework64" : "Framework";
            string messages = @"%SystemRoot%\Microsoft.NET\" + framework + @"\v4.0.30319\EventLogMessages.dll";
            if (!File.Exists(Environment.ExpandEnvironmentVariables(messages))) return;
            using (RegistryKey key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).CreateSubKey(EventSourceKeyPath))
            {
                key.SetValue("EventMessageFile", messages, RegistryValueKind.ExpandString);
            }
        }

        // Deletes a file; when it is in use, as administrator, schedules it for the next restart.
        static bool TryRemove(string path, bool machine)
        {
            try
            {
                File.Delete(path);
                return true;
            }
            catch (IOException) {}
            catch (UnauthorizedAccessException) {}
            if (machine) MoveFileExW(path, null, MOVEFILE_DELAY_UNTIL_REBOOT);
            return false;
        }

        static bool IsAdministrator()
        {
            using (WindowsIdentity id = WindowsIdentity.GetCurrent())
            {
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
        }

        static int RelaunchElevated(string[] rawArgs)
        {
            StringBuilder sb = new StringBuilder();
            foreach (string a in rawArgs)
            {
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(Program.EscapeArgument(a));
            }
            ProcessStartInfo psi = new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, sb.ToString());
            psi.UseShellExecute = true;
            psi.Verb = "runas";
            try
            {
                using (Process p = Process.Start(psi))
                {
                    p.WaitForExit();
                    return p.ExitCode;
                }
            }
            catch (Win32Exception ex)
            {
                if (ex.NativeErrorCode == ExitCodes.Cancelled) return ExitCodes.Cancelled;
                throw;
            }
        }

        static bool SamePath(string a, string b)
        {
            return string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        }

        static void Notify(Options o, string message, bool error)
        {
            if (o.Quiet || !Environment.UserInteractive) return;
            const uint MB_ICONERROR = 0x10, MB_ICONINFORMATION = 0x40, MB_SETFOREGROUND = 0x10000;
            MessageBoxW(IntPtr.Zero, message, Program.Name, (error ? MB_ICONERROR : MB_ICONINFORMATION) | MB_SETFOREGROUND);
        }
    }
}
