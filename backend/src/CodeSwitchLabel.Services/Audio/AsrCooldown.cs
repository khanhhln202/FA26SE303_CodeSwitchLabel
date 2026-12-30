using CodeSwitchLabel.Services.Common;

namespace CodeSwitchLabel.Services.Audio;

internal sealed class AsrCooldownException(DateTimeOffset? retryAt)
    : UnprocessableException("asr_rate_limited", "ASR is waiting for the provider retry window.")
{
    public DateTimeOffset? RetryAt { get; } = retryAt;
}

internal sealed class AsrCooldown(TimeProvider? time = null)
{
    private readonly TimeProvider clock = time ?? TimeProvider.System;
    private readonly object sync = new();
    private DateTimeOffset? until;
    private bool probing;

    internal DateTimeOffset? Until { get { lock (sync) return until; } }
    internal bool IsPaused { get { lock (sync) return probing || until > clock.GetUtcNow(); } }

    public void Pause(TimeSpan wait)
    {
        lock (sync)
        {
            var end = clock.GetUtcNow() + wait;
            if (until is null || end > until) until = end;
        }
    }

    public IDisposable? Enter()
    {
        lock (sync)
        {
            if (probing || until > clock.GetUtcNow())
                throw new AsrCooldownException(until);
            if (until is null) return null;
            probing = true;
            until = null;
            return new Probe(this);
        }
    }

    private sealed class Probe(AsrCooldown owner) : IDisposable
    {
        public void Dispose()
        {
            lock (owner.sync) owner.probing = false;
        }
    }
}
