// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Emby.CreditsMarker.Core
{
    /// <summary>Runs ffmpeg once and hands back what it printed. The only place a process is started.</summary>
    public static class Ffmpeg
    {
        public sealed class Output
        {
            public byte[] Stdout;
            public string Stderr;
            public int ExitCode;
        }

        public static Output Run(string ffmpegPath, IEnumerable<string> args, int timeoutSeconds, CancellationToken ct)
        {
            var psi = new ProcessStartInfo
            {
                FileName = ffmpegPath,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            foreach (var a in args) psi.ArgumentList.Add(a);

            using (var p = new Process { StartInfo = psi })
            {
                p.Start();
                // Read both pipes at once: draining one while the other fills up would hang ffmpeg.
                var stdout = Task.Run(() => ReadAll(p.StandardOutput.BaseStream));
                var stderr = Task.Run(() => p.StandardError.ReadToEnd());

                var clock = Stopwatch.StartNew();
                while (!p.WaitForExit(500))
                {
                    if (ct.IsCancellationRequested) { Kill(p); throw new OperationCanceledException(ct); }
                    if (clock.Elapsed.TotalSeconds > timeoutSeconds) { Kill(p); throw new TimeoutException("ffmpeg took longer than " + timeoutSeconds + "s"); }
                }
                p.WaitForExit();
                return new Output { Stdout = stdout.GetAwaiter().GetResult(), Stderr = stderr.GetAwaiter().GetResult(), ExitCode = p.ExitCode };
            }
        }

        private static byte[] ReadAll(Stream s)
        {
            using (var ms = new MemoryStream())
            {
                s.CopyTo(ms, 65536);
                return ms.ToArray();
            }
        }

        private static void Kill(Process p)
        {
            try { if (!p.HasExited) p.Kill(); } catch { }
        }
    }
}
