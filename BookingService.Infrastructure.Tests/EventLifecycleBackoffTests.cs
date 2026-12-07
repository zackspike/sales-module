using BookingService.Infrastructure.Messaging;

namespace BookingService.Infrastructure.Tests;

public class EventLifecycleBackoffTests
{
    private static readonly TimeSpan Base = TimeSpan.FromSeconds(5);

    [Theory]
    [InlineData(0, 5)]
    [InlineData(1, 10)]
    [InlineData(2, 20)]
    [InlineData(5, 160)]
    public void The_wait_doubles_with_each_failure_and_keeps_half_of_it_fixed(int failures, int ceilingSeconds)
    {
        var ceiling = TimeSpan.FromSeconds(ceilingSeconds);

        Assert.Equal(ceiling / 2, EventLifecycleConsumer.RetryDelayFor(failures, Base, null, new FixedRandom(0)));
        Assert.Equal(ceiling, EventLifecycleConsumer.RetryDelayFor(failures, Base, null, new FixedRandom(1)));
    }

    [Theory]
    [InlineData(7)]
    [InlineData(100)]
    public void The_wait_stops_growing_at_the_maximum(int failures)
    {
        Assert.Equal(
            EventLifecycleConsumer.MaxRetryDelay,
            EventLifecycleConsumer.RetryDelayFor(failures, Base, null, new FixedRandom(1)));
    }

    [Fact]
    public void The_wait_is_never_shorter_than_Retry_After()
    {
        var retryAfter = TimeSpan.FromSeconds(30);

        Assert.Equal(retryAfter, EventLifecycleConsumer.RetryDelayFor(0, Base, retryAfter, new FixedRandom(1)));
        Assert.Equal(
            TimeSpan.FromSeconds(40),
            EventLifecycleConsumer.RetryDelayFor(3, Base, TimeSpan.FromSeconds(2), new FixedRandom(1)));
    }

    private sealed class FixedRandom(double value) : Random
    {
        public override double NextDouble() => value;
    }
}
