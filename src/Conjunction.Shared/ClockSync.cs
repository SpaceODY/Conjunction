using System;

namespace Conjunction.Shared
{
    /// <summary>
    /// Estimates (server monotonic time - local monotonic time) from NTP-style exchanges.
    /// t0 = client send, t1 = server receive, t2 = server send, t3 = client receive (all microseconds).
    /// The sample with the lowest round trip in a short window has the least queueing delay, so its
    /// offset is the most trustworthy. The published offset slews towards it; it only jumps when far off.
    /// Thread-safe: samples arrive on the network thread, readers are on the main thread.
    /// </summary>
    public sealed class ClockSync
    {
        public const int Window = 8;
        public const int SamplesToSync = 5;
        private const long SnapThresholdUs = 50000;   // 50 ms: jump instead of slewing
        private const double SlewFraction = 0.25;

        private struct Sample { public long Offset; public long Rtt; }

        private readonly object _lock = new object();
        private readonly Sample[] _samples = new Sample[Window];
        private int _count, _next;
        private double _offsetUs;
        private long _bestRttUs, _lastRttUs, _spreadUs;
        private int _total;

        public bool Synced { get { lock (_lock) return _total >= SamplesToSync; } }
        public int SampleCount { get { lock (_lock) return _total; } }
        /// <summary>Lowest round trip in the window (microseconds).</summary>
        public long BestRttUs { get { lock (_lock) return _bestRttUs; } }
        public long LastRttUs { get { lock (_lock) return _lastRttUs; } }
        /// <summary>Max - min raw offset in the window: a rough bound on how noisy the link is.</summary>
        public long SpreadUs { get { lock (_lock) return _spreadUs; } }
        public long OffsetUs { get { lock (_lock) return (long)_offsetUs; } }

        public long ServerNowUs() { return MonoClock.NowUs + OffsetUs; }
        public long ToServerUs(long localUs) { return localUs + OffsetUs; }

        public void Reset()
        {
            lock (_lock) { _count = 0; _next = 0; _total = 0; _offsetUs = 0; _bestRttUs = 0; _lastRttUs = 0; _spreadUs = 0; }
        }

        public void AddSample(long t0, long t1, long t2, long t3)
        {
            long rtt = (t3 - t0) - (t2 - t1);
            if (rtt < 0 || t3 < t0) return; // corrupt or reordered
            long offset = ((t1 - t0) + (t2 - t3)) / 2;

            lock (_lock)
            {
                _samples[_next].Offset = offset; _samples[_next].Rtt = rtt;
                _next = (_next + 1) % Window;
                if (_count < Window) _count++;
                _total++;
                _lastRttUs = rtt;

                int best = 0; long min = long.MaxValue, max = long.MinValue;
                for (int i = 0; i < _count; i++)
                {
                    if (_samples[i].Rtt < _samples[best].Rtt) best = i;
                    if (_samples[i].Offset < min) min = _samples[i].Offset;
                    if (_samples[i].Offset > max) max = _samples[i].Offset;
                }
                _bestRttUs = _samples[best].Rtt;
                _spreadUs = max - min;

                double target = _samples[best].Offset;
                if (_total == 1 || Math.Abs(target - _offsetUs) > SnapThresholdUs) _offsetUs = target;
                else _offsetUs += (target - _offsetUs) * SlewFraction;
            }
        }
    }
}
