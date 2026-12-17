#nullable enable
using System;
using AIFramework.Core.Gameplay;
using Xunit;

namespace AIFramework.Core.Tests.Gameplay
{
    public sealed class PresentationFeedbackBufferTests
    {
        private readonly struct SampleFeedback
        {
            public SampleFeedback(int id, int scoreDelta)
            {
                Id = id;
                ScoreDelta = scoreDelta;
            }

            public int Id { get; }

            public int ScoreDelta { get; }
        }

        [Fact]
        public void EnqueueAndDequeue_PreservesFifoOrder()
        {
            var buffer = new PresentationFeedbackBuffer<SampleFeedback>(capacity: 4);

            buffer.Enqueue(new SampleFeedback(1, 10));
            buffer.Enqueue(new SampleFeedback(2, 20));
            buffer.Enqueue(new SampleFeedback(3, -500));

            Assert.Equal(3, buffer.PendingFeedbackCount);
            Assert.Equal(0, buffer.DroppedCount);

            Assert.True(buffer.TryDequeueFeedback(out SampleFeedback first));
            Assert.Equal(1, first.Id);
            Assert.Equal(10, first.ScoreDelta);

            Assert.True(buffer.TryDequeueFeedback(out SampleFeedback second));
            Assert.Equal(2, second.Id);

            Assert.True(buffer.TryDequeueFeedback(out SampleFeedback third));
            Assert.Equal(3, third.Id);
            Assert.Equal(-500, third.ScoreDelta);

            Assert.Equal(0, buffer.PendingFeedbackCount);
            Assert.False(buffer.TryDequeueFeedback(out _));
        }

        [Fact]
        public void EnqueueBeyondCapacity_OverwritesOldestAndCountsDrops()
        {
            var buffer = new PresentationFeedbackBuffer<SampleFeedback>(capacity: 2);

            buffer.Enqueue(new SampleFeedback(1, 10));
            buffer.Enqueue(new SampleFeedback(2, 20));
            buffer.Enqueue(new SampleFeedback(3, 30));
            buffer.Enqueue(new SampleFeedback(4, 40));

            Assert.Equal(2, buffer.PendingFeedbackCount);
            Assert.Equal(2, buffer.DroppedCount);

            Assert.True(buffer.TryDequeueFeedback(out SampleFeedback first));
            Assert.Equal(3, first.Id);

            Assert.True(buffer.TryDequeueFeedback(out SampleFeedback second));
            Assert.Equal(4, second.Id);

            Assert.False(buffer.TryDequeueFeedback(out _));
        }

        [Fact]
        public void ClearFeedback_EmptiesBufferWithoutResettingDroppedCount()
        {
            var buffer = new PresentationFeedbackBuffer<SampleFeedback>(capacity: 2);
            buffer.Enqueue(new SampleFeedback(1, 10));
            buffer.Enqueue(new SampleFeedback(2, 20));
            buffer.Enqueue(new SampleFeedback(3, 30));

            buffer.ClearFeedback();

            Assert.Equal(0, buffer.PendingFeedbackCount);
            Assert.Equal(1, buffer.DroppedCount);
            Assert.False(buffer.TryDequeueFeedback(out _));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-4)]
        public void Constructor_NonPositiveCapacity_Throws(int invalidCapacity)
        {
            Assert.Throws<ArgumentOutOfRangeException>(
                () => new PresentationFeedbackBuffer<SampleFeedback>(invalidCapacity));
        }
    }
}
