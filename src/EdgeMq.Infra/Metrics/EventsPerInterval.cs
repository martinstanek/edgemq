using System;
using System.Threading;

namespace EdgeMq.Infra.Metrics;

public sealed class EventsPerInterval
{
    public const int MaxSecondsEvaluation = 60;

    private readonly LimitedSizeAddOnlyStampStack _stack = new(MaxSecondsEvaluation);
    private readonly TimeProvider _timeProvider;
    private readonly Lock _lock = new();

    public EventsPerInterval() : this(TimeProvider.System) { }

    public EventsPerInterval(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
    }

    public void AddEvents(uint count)
    {
        lock (_lock)
        {
            var now = _timeProvider.GetUtcNow();

            if (_stack.Count > 0 && SecondsSince(_stack.MostRecent(), now) < 1)
            {
                _stack.MostRecent().Increment(count);
                return;
            }

            _stack.Push(count, now);
        }
    }

    public double CurrentEventsPerSecond()
    {
        lock (_lock)
        {
            if (_stack.Count == 0)
            {
                return 0;
            }

            var seconds = Math.Max(1, SecondsSince(_stack.Oldest(), _timeProvider.GetUtcNow()));

            return _stack.Sum / seconds;
        }
    }

    private int GetCount()
    {
        lock (_lock)
        {
            return _stack.Count;
        }
    }

    private static double SecondsSince(Stamp stamp, DateTimeOffset now)
    {
        return (now - stamp.Time).TotalSeconds;
    }

    public int Count => GetCount();
}