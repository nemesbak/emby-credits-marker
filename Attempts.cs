// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Emby.CreditsMarker
{
    /// <summary>
    /// Remembers videos that were analysed without finding the credits, so the nightly task doesn't
    /// spend every night on the same hopeless files. They are retried after <see cref="RetryDays"/>.
    /// Stored as a small JSON file next to the plugin's settings.
    /// </summary>
    internal sealed class Attempts
    {
        public const int RetryDays = 30;

        private readonly string _file;
        private readonly Dictionary<long, DateTime> _failed;

        public Attempts(string folder)
        {
            _file = string.IsNullOrEmpty(folder) ? null : Path.Combine(folder, "CreditsMarker.attempts.json");
            _failed = Load(_file);
        }

        public bool TriedRecently(long id)
            => _failed.TryGetValue(id, out var when) && (DateTime.UtcNow - when).TotalDays < RetryDays;

        public void Failed(long id) => _failed[id] = DateTime.UtcNow;

        public void Succeeded(long id) => _failed.Remove(id);

        public void Save()
        {
            if (_file == null) return;
            try
            {
                var cutoff = DateTime.UtcNow.AddDays(-RetryDays);
                var data = _failed.Where(kv => kv.Value > cutoff).ToDictionary(kv => kv.Key.ToString(), kv => kv.Value);
                File.WriteAllText(_file, JsonSerializer.Serialize(data));
            }
            catch { /* only an optimisation - losing it means some files get re-analysed */ }
        }

        private static Dictionary<long, DateTime> Load(string file)
        {
            var map = new Dictionary<long, DateTime>();
            try
            {
                if (file == null || !File.Exists(file)) return map;
                var data = JsonSerializer.Deserialize<Dictionary<string, DateTime>>(File.ReadAllText(file));
                foreach (var kv in data ?? new Dictionary<string, DateTime>())
                    if (long.TryParse(kv.Key, out var id)) map[id] = kv.Value;
            }
            catch { }
            return map;
        }
    }
}
