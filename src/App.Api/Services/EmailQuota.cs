namespace App.Api.Services;

/// <summary>
/// Hourly cap on recruiter-composed emails per company (per user without one), in memory: app-svc runs
/// as one replica. A slot is reserved before sending, so concurrent requests cannot pass the limit, and
/// given back when the send fails. A retry under an Idempotency-Key that already went out takes no slot,
/// as notif-svc does not send it twice.
/// </summary>
public sealed class EmailQuota(TimeProvider? clock = null)
{
    public const int MaxPerHour = 60;
    private static readonly TimeSpan Window = TimeSpan.FromHours(1);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Dictionary<string, Bucket> _buckets = new();
    private readonly object _lock = new();

    /// <summary>Null when the limit is reached. <paramref name="sendKey"/> is null when the client sent no key.</summary>
    public Reservation? TryReserve(string owner, string? sendKey)
    {
        lock (_lock)
        {
            var now = _clock.GetUtcNow();
            if (!_buckets.TryGetValue(owner, out var bucket) || now - bucket.Start >= Window)
                _buckets[owner] = bucket = new Bucket(now);

            if (sendKey is not null && bucket.SentKeys.Contains(sendKey))
                return new Reservation(this, bucket, sendKey, held: false);

            if (bucket.Count >= MaxPerHour)
                return null;

            bucket.Count++;
            return new Reservation(this, bucket, sendKey, held: true);
        }
    }

    internal sealed class Bucket(DateTimeOffset start)
    {
        public DateTimeOffset Start { get; } = start;
        public int Count { get; set; }
        public HashSet<string> SentKeys { get; } = [];
    }

    /// <summary>One slot. Call <see cref="Commit"/> or <see cref="Release"/> once; otherwise it stays used.</summary>
    public sealed class Reservation
    {
        private readonly EmailQuota _quota;
        private readonly Bucket _bucket;
        private readonly string? _sendKey;
        private bool _held;

        internal Reservation(EmailQuota quota, Bucket bucket, string? sendKey, bool held)
        {
            _quota = quota;
            _bucket = bucket;
            _sendKey = sendKey;
            _held = held;
        }

        /// <summary>The message went out. A concurrent duplicate of the same key is counted once.</summary>
        public void Commit()
        {
            lock (_quota._lock)
            {
                if (_held && _sendKey is not null && !_bucket.SentKeys.Add(_sendKey))
                    _bucket.Count--;
                _held = false;
            }
        }

        /// <summary>Nothing went out: the slot is free again.</summary>
        public void Release()
        {
            lock (_quota._lock)
            {
                if (_held)
                    _bucket.Count--;
                _held = false;
            }
        }
    }
}
