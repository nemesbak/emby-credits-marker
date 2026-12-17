// SPDX-License-Identifier: MIT
namespace Emby.CreditsMarker.Core
{
    /// <summary>The detection knobs, already clamped to sane ranges. Plain data: no Emby types.</summary>
    public sealed class Settings
    {
        public bool FastKeyframeScan = true;
        public double MinBlackSeconds = 3.0;
        public double EarliestFraction = 0.82;   // ignore black blocks before this point
        public double LatestFraction = 0.99;     // ...and after this one
        public double TailFraction = 0.20;       // only decode the last N of the file
        public bool Fingerprint = true;
        public double FingerprintTailFraction = 0.30;
        public double FingerprintMinRunSeconds = 20;
        public double? FixedFallbackFraction;    // null = off
        public int TimeoutSeconds = 900;

        public static double Clamp(double v, double lo, double hi) => v < lo ? lo : (v > hi ? hi : v);
    }
}
