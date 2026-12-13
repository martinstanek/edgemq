using System;
using System.Threading.Tasks;
using EdgeMq.Infra.Metrics;
using EdgeMq.UnitTests.Support;
using Shouldly;
using Xunit;

namespace EdgeMq.UnitTests.Infra.Metrics;

public sealed class EventsPerIntervalTests
{
    private readonly ManualTimeProvider _clock = new();

    [Fact]
    public void CurrentEventsPerSecond_NoEvents_ReturnsZero()
    {
        var meter = new EventsPerInterval(_clock);

        var result = meter.CurrentEventsPerSecond();

        result.ShouldBe(0);
    }

    [Fact]
    public void CurrentEventsPerSecond_AllEventsZero_ReturnsZero()
    {
        var meter = new EventsPerInterval(_clock);

        meter.AddEvents(0);
        meter.AddEvents(0);
        meter.AddEvents(0);

        var result = meter.CurrentEventsPerSecond();

        result.ShouldBe(0);
    }

    [Fact]
    public void CurrentEventsPerSecond_ThreeEventsInSecond_ReturnsResult()
    {
        var meter = new EventsPerInterval(_clock);

        meter.AddEvents(1);
        meter.AddEvents(2);
        meter.AddEvents(3);

        var result = meter.CurrentEventsPerSecond();

        result.ShouldBe(6);
        meter.Count.ShouldBe(1);
    }

    [Fact]
    public void CurrentEventsPerSecond_ThreeEventsInEverySecond_ReturnsResult()
    {
        var meter = new EventsPerInterval(_clock);

        AddEventsEverySecond(meter, count: 1, seconds: 3);

        var result = meter.CurrentEventsPerSecond();

        result.ShouldBe(1);
        meter.Count.ShouldBe(3);
    }

    [Fact]
    public void CurrentEventsPerSecond_ThreeEventsIn9Seconds_ReturnsResult()
    {
        var meter = new EventsPerInterval(_clock);

        meter.AddEvents(2);
        _clock.Advance(TimeSpan.FromSeconds(8));
        meter.AddEvents(1);
        _clock.Advance(TimeSpan.FromSeconds(1));

        var result = meter.CurrentEventsPerSecond();

        result.ShouldBe(3d / 9);
        meter.Count.ShouldBe(2);
    }

    [Fact]
    public void CurrentEventsPerSecond_90sOfEvents_CountsLast60()
    {
        var meter = new EventsPerInterval(_clock);

        AddEventsEverySecond(meter, count: 2, seconds: 90);

        var result = meter.CurrentEventsPerSecond();

        result.ShouldBe(2);
        meter.Count.ShouldBe(EventsPerInterval.MaxSecondsEvaluation);
    }

    [Fact]
    public void CurrentEventsPerSecond_SingleBurstThenSilence_RateDecays()
    {
        var meter = new EventsPerInterval(_clock);

        meter.AddEvents(500);
        _clock.Advance(TimeSpan.FromSeconds(10));

        var result = meter.CurrentEventsPerSecond();

        result.ShouldBe(50);
    }

    [Fact]
    public void AddEvents_ManyThreadsInSameSecond_NoEventLost()
    {
        const int events = 200_000;

        var meter = new EventsPerInterval(_clock);

        Parallel.For(0, events, _ => meter.AddEvents(1));

        var result = meter.CurrentEventsPerSecond();

        result.ShouldBe(events);
        meter.Count.ShouldBe(1);
    }

    private void AddEventsEverySecond(EventsPerInterval meter, uint count, int seconds)
    {
        for (var i = 0; i < seconds; i++)
        {
            meter.AddEvents(count);
            _clock.Advance(TimeSpan.FromSeconds(1));
        }
    }
}
