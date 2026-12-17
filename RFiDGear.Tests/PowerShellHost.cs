using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;

namespace RFiDGear.Tests
{
    /// <summary>
    /// Runs a PowerShell script file the way the scripts of this repository are run: in Windows PowerShell, which is always there and which
    /// the batch files fall back to, and in PowerShell 7, which they prefer, when it is installed.
    /// </summary>
    internal static class PowerShellHost
    {
        /// <summary>Gets the shells to run a script in: Windows PowerShell, and PowerShell 7 if it can be started.</summary>
        /// <returns>The names of the executables.</returns>
        internal static IEnumerable<string> Shells()
        {
            yield return "powershell.exe";

            string? seven = null;
            try
            {
                using var probe = Process.Start(new ProcessStartInfo("pwsh.exe", "-NoProfile -Command exit") { UseShellExecute = false, CreateNoWindow = true });
                probe!.WaitForExit();
                seven = "pwsh.exe";
            }
            catch (Win32Exception)
            {
                // PowerShell 7 is not installed: the test runs in Windows PowerShell only.
            }

            if (seven != null)
            {
                yield return seven;
            }
        }

        /// <summary>Runs a script file and returns everything that it wrote.</summary>
        /// <param name="shell">The executable (see <see cref="Shells"/>).</param>
        /// <param name="script">The path of the script file.</param>
        /// <returns>The standard output followed by the standard error.</returns>
        internal static string Run(string shell, string script)
        {
            var start = new ProcessStartInfo(shell)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script })
            {
                start.ArgumentList.Add(argument);
            }

            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(TimeSpan.FromMinutes(2)))
            {
                process.Kill(entireProcessTree: true);
                throw new TimeoutException("The shell did not end.");
            }

            return output.Result + errors.Result;
        }
    }
}
