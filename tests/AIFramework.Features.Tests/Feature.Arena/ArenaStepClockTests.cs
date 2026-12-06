using AIFramework.Features.Arena;
using Xunit;

namespace AIFramework.Features.Tests.Arena
{
    public sealed class ArenaStepClockTests
    {
        [Theory]
        [InlineData(30)]
        [InlineData(60)]
        [InlineData(120)]
        public void Consume_DifferentUpdateRatesProduceTheSameLogicalSteps(int updates)
        {
            var clock = new ArenaStepClock(1f / 60f);
            int steps = 0;
            for (int i = 0; i < updates; i++)
            {
                steps += clock.Consume(1f / updates);
            }

            Assert.Equal(60, steps);
        }

        [Fact]
        public void Consume_CapsCatchupAndPreservesTheRemainingTime()
        {
            var clock = new ArenaStepClock(0.125f);

            Assert.Equal(8, clock.Consume(3f));
            Assert.Equal(8, clock.Consume(0.125f));
            Assert.Equal(8, clock.Consume(0.125f));
            Assert.Equal(3, clock.Consume(0.125f));
        }

        [Theory]
        [InlineData(0f)]
        [InlineData(-1f)]
        [InlineData(float.NaN)]
        [InlineData(float.PositiveInfinity)]
        public void InvalidStepFallsBackAndInvalidElapsedTimeLeavesTheRemainder(float invalidTime)
        {
            var clock = new ArenaStepClock(invalidTime);

            Assert.Equal(1f / 60f, clock.StepSeconds);
            Assert.Equal(0, clock.Consume(1f / 120f));
            Assert.Equal(0, clock.Consume(invalidTime));
            Assert.Equal(1, clock.Consume(1f / 120f));
        }
    }
}
