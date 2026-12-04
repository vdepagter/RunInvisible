// RunInvisible.cs
// https://github.com/vdepagter/RunInvisible
//
// A lightweight, zero-dependency Windows GUI application to launch programs,
// PowerShell scripts, and batch files completely hidden without console flashes
// or focus disruptions.
//
// Inspired by runInvisible.vbs from Cisco ASA; a native successor that is free of
// VBScript deprecation warnings.
//
// Features:
// - Windows GUI Subsystem (/target:winexe): Windows OS never allocates a console host
//   (conhost.exe / terminal), eliminating console window popup flashes and focus theft.
// - Smart PowerShell resolution:
//     * Prefers modern PowerShell (pwsh.exe / PowerShell 7+) if installed.
//     * Inspects target .ps1 scripts for #Requires directives:
//         - '#Requires -PSEdition Desktop' -> forces Windows PowerShell (powershell.exe)
//         - '#Requires -PSEdition Core'    -> forces PowerShell Core (pwsh.exe)
//         - '#Requires -Version 6/7+'      -> forces PowerShell Core (pwsh.exe)
//     * Supports script comments (e.g., '# Engine: pwsh' or '# Runner: powershell').
//     * Command-line overrides: --pwsh / --powershell.
//     * Graceful fallback to Windows PowerShell (powershell.exe) if pwsh is absent.
// - Execution modes:
//     * Default: waits for child process and returns its exit code (ideal for Task Scheduler).
//     * --no-wait / -nowait: asynchronous fire-and-forget (matches WScript.Shell.Run ..., 0, False).
// - Direct script execution:
//     * .ps1: automatically wrapped with resolved PowerShell engine and bypass flags.
//     * .bat / .cmd: automatically wrapped with cmd.exe /c.
//
// Compilation: see build.ps1 (uses the csc.exe that ships with Windows).
//
// MIT License, Copyright (c) 2026 Valentijn de Pagter

using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

[assembly: AssemblyTitle("RunInvisible")]
[assembly: AssemblyDescription("Runs programs and scripts without a console window")]
[assembly: AssemblyProduct("RunInvisible")]
[assembly: AssemblyCompany("Valentijn de Pagter")]
[assembly: AssemblyCopyright("Copyright (c) 2026 Valentijn de Pagter, MIT License")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]
[assembly: AssemblyInformationalVersion("1.0.0")]
[assembly: ComVisible(false)]

namespace RunInvisible
{
    static class Program
    {
        enum PowerShellPreference
        {
            Auto,
            ForcePwsh,
            ForceWinPowerShell
        }

        [STAThread]
        static int Main(string[] rawArgs)
        {
            try
            {
                if (rawArgs == null || rawArgs.Length == 0)
                {
                    return 1;
                }

                int argIndex = 0;
                bool waitForExit = true;
                PowerShellPreference psPreference = PowerShellPreference.Auto;

                // Parse optional flags
                while (argIndex < rawArgs.Length)
                {
                    string a = rawArgs[argIndex];

                    if (string.Equals(a, "--no-wait", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(a, "-nowait", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(a, "/nowait", StringComparison.OrdinalIgnoreCase))
                    {
                        waitForExit = false;
                        argIndex++;
                    }
                    else if (string.Equals(a, "--wait", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(a, "-wait", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(a, "/wait", StringComparison.OrdinalIgnoreCase))
                    {
                        waitForExit = true;
                        argIndex++;
                    }
                    else if (string.Equals(a, "--pwsh", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(a, "-pwsh", StringComparison.OrdinalIgnoreCase))
                    {
                        psPreference = PowerShellPreference.ForcePwsh;
                        argIndex++;
                    }
                    else if (string.Equals(a, "--powershell", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(a, "-powershell", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(a, "--winps", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(a, "-winps", StringComparison.OrdinalIgnoreCase))
                    {
                        psPreference = PowerShellPreference.ForceWinPowerShell;
                        argIndex++;
                    }
                    else
                    {
                        break;
                    }
                }

                if (argIndex >= rawArgs.Length)
                {
                    return 1;
                }

                string targetExe = rawArgs[argIndex];
                argIndex++;

                // Directory the child starts in: the script's folder for .ps1/.bat/.cmd,
                // the program's folder for an executable given by path.
                string workingDir = null;

                // Handle single-string command line input
                string targetArgs = "";
                if (argIndex >= rawArgs.Length && !File.Exists(targetExe) && targetExe.Contains(" "))
                {
                    string[] parts = SplitFirstToken(targetExe);
                    targetExe = parts[0];
                    targetArgs = parts[1];
                }
                else
                {
                    StringBuilder sb = new StringBuilder();
                    for (int i = argIndex; i < rawArgs.Length; i++)
                    {
                        if (sb.Length > 0) sb.Append(" ");
                        sb.Append(EscapeArgument(rawArgs[i]));
                    }
                    targetArgs = sb.ToString();
                }

                // Convenience: if target is a .ps1 script, automatically resolve engine and wrap
                if (targetExe.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase))
                {
                    string scriptFullPath = Path.GetFullPath(targetExe);
                    workingDir = Path.GetDirectoryName(scriptFullPath);

                    // If not explicitly overridden via CLI flags, inspect script header
                    if (psPreference == PowerShellPreference.Auto)
                    {
                        psPreference = DetectScriptPowerShellPreference(scriptFullPath);
                    }

                    string resolvedShell = ResolvePowerShellExe(psPreference);
                    string psArgs = "-ExecutionPolicy Bypass -NoProfile -File \"" + scriptFullPath + "\"";
                    if (!string.IsNullOrEmpty(targetArgs))
                    {
                        psArgs += " " + targetArgs;
                    }

                    targetExe = resolvedShell;
                    targetArgs = psArgs;
                }
                // Convenience: if target is a .bat or .cmd script, launch via cmd.exe
                else if (targetExe.EndsWith(".bat", StringComparison.OrdinalIgnoreCase) ||
                         targetExe.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase))
                {
                    string scriptFullPath = Path.GetFullPath(targetExe);
                    workingDir = Path.GetDirectoryName(scriptFullPath);
                    string cmdArgs = "/c \"\"" + scriptFullPath + "\"";
                    if (!string.IsNullOrEmpty(targetArgs))
                    {
                        cmdArgs += " " + targetArgs;
                    }
                    cmdArgs += "\"";

                    targetExe = "cmd.exe";
                    targetArgs = cmdArgs;
                }

                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = targetExe;
                psi.Arguments = targetArgs;
                psi.CreateNoWindow = true;
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                psi.UseShellExecute = false;

                // Determine working directory
                try
                {
                    if (workingDir == null && File.Exists(targetExe))
                    {
                        workingDir = Path.GetDirectoryName(Path.GetFullPath(targetExe));
                    }
                }
                catch {}
                psi.WorkingDirectory = !string.IsNullOrEmpty(workingDir) && Directory.Exists(workingDir)
                    ? workingDir
                    : Environment.CurrentDirectory;

                using (Process proc = Process.Start(psi))
                {
                    if (proc == null)
                    {
                        return 2;
                    }

                    if (waitForExit)
                    {
                        proc.WaitForExit();
                        return proc.ExitCode;
                    }

                    return 0;
                }
            }
            catch (Exception ex)
            {
                try
                {
                    string logFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "runInvisible-error.log");
                    File.AppendAllText(logFile, string.Format("[{0}] ERROR: {1}\r\nStack: {2}\r\n",
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"), ex.Message, ex.StackTrace));
                }
                catch {}
                return 99;
            }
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

                        // Check #Requires directives
                        if (trimmed.StartsWith("#Requires", StringComparison.OrdinalIgnoreCase))
                        {
                            // Desktop Edition explicitly requires Windows PowerShell (powershell.exe)
                            if (trimmed.IndexOf("Desktop", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                return PowerShellPreference.ForceWinPowerShell;
                            }

                            // Core Edition explicitly requires PowerShell Core (pwsh.exe)
                            if (trimmed.IndexOf("Core", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                return PowerShellPreference.ForcePwsh;
                            }

                            // #Requires -Version X
                            Match m = Regex.Match(trimmed, @"-Version\s+([0-9]+(?:\.[0-9]+)?)", RegexOptions.IgnoreCase);
                            if (m.Success)
                            {
                                double ver;
                                if (double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out ver))
                                {
                                    if (ver >= 6.0)
                                    {
                                        return PowerShellPreference.ForcePwsh;
                                    }
                                }
                            }
                        }

                        // Check author comment directives (e.g., '# Engine: pwsh' or '# Runner: powershell')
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
            string pwshPath = FindExecutableInPath("pwsh.exe");
            if (string.IsNullOrEmpty(pwshPath))
            {
                pwshPath = FindPwshKnownLocations();
            }

            string winPsPath = FindExecutableInPath("powershell.exe");
            if (string.IsNullOrEmpty(winPsPath))
            {
                winPsPath = FindWindowsPowerShellKnownLocations();
            }

            if (pref == PowerShellPreference.ForcePwsh)
            {
                return !string.IsNullOrEmpty(pwshPath) ? pwshPath : "pwsh.exe";
            }

            if (pref == PowerShellPreference.ForceWinPowerShell)
            {
                return !string.IsNullOrEmpty(winPsPath) ? winPsPath : "powershell.exe";
            }

            // Default: Prefer pwsh if installed, otherwise fallback to powershell
            if (!string.IsNullOrEmpty(pwshPath))
            {
                return pwshPath;
            }

            return !string.IsNullOrEmpty(winPsPath) ? winPsPath : "powershell.exe";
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
                        if (files != null && files.Length > 0)
                        {
                            Array.Sort(files);
                            return files[files.Length - 1]; // pick highest version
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
            try
            {
                string windir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                if (!string.IsNullOrEmpty(windir))
                {
                    string ps1 = Path.Combine(windir, "System32\\WindowsPowerShell\\v1.0\\powershell.exe");
                    if (File.Exists(ps1)) return ps1;
                }
            }
            catch {}

            return null;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        static extern uint SearchPath(string lpPath, string lpFileName, string lpExtension, uint nBufferLength, StringBuilder lpBuffer, out IntPtr lpFilePart);

        static string FindExecutableInPath(string exeName)
        {
            try
            {
                StringBuilder sb = new StringBuilder(1024);
                IntPtr filePart;
                uint len = SearchPath(null, exeName, ".exe", (uint)sb.Capacity, sb, out filePart);
                if (len > 0 && len < sb.Capacity)
                {
                    string found = sb.ToString();
                    if (File.Exists(found)) return found;
                }
            }
            catch {}

            return null;
        }

        static string EscapeArgument(string arg)
        {
            if (string.IsNullOrEmpty(arg)) return "\"\"";
            if (!arg.Contains(" ") && !arg.Contains("\t") && !arg.Contains("\""))
            {
                return arg;
            }

            // Standard Win32 argument escaping according to CommandLineToArgvW rules
            StringBuilder sb = new StringBuilder();
            sb.Append('"');
            int backslashes = 0;
            for (int i = 0; i < arg.Length; i++)
            {
                char c = arg[i];
                if (c == '\\')
                {
                    backslashes++;
                }
                else if (c == '"')
                {
                    sb.Append(new string('\\', (backslashes * 2) + 1));
                    sb.Append('"');
                    backslashes = 0;
                }
                else
                {
                    if (backslashes > 0)
                    {
                        sb.Append(new string('\\', backslashes));
                        backslashes = 0;
                    }
                    sb.Append(c);
                }
            }

            if (backslashes > 0)
            {
                // Double backslashes before the closing quote
                sb.Append(new string('\\', backslashes * 2));
            }
            sb.Append('"');

            return sb.ToString();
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
}
