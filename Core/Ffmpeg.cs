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

        /// <summary>Test tool only: when set, identical calls are answered from files in this folder.</summary>
        public static string CacheDir;

        public static Output Run(string ffmpegPath, IEnumerable<string> args, int timeoutSeconds, CancellationToken ct)
        {
            if (CacheDir == null) return Start(ffmpegPath, args, timeoutSeconds, ct);
            var key = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join("\u0001", args))));
            var file = Path.Combine(CacheDir, key);
            if (File.Exists(file + ".out"))
                return new Output { Stdout = File.ReadAllBytes(file + ".out"), Stderr = File.ReadAllText(file + ".err"), ExitCode = 0 };
            var o = Start(ffmpegPath, args, timeoutSeconds, ct);
            File.WriteAllText(file + ".err", o.Stderr ?? "");
            File.WriteAllBytes(file + ".out", o.Stdout ?? new byte[0]);
            return o;
        }

        private static Output Start(string ffmpegPath, IEnumerable<string> args, int timeoutSeconds, CancellationToken ct)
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
