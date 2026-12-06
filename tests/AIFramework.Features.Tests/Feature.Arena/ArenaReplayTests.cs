using AIFramework.Features.Arena;
using Xunit;

namespace AIFramework.Features.Tests.Arena
{
    public sealed class ArenaReplayTests
    {
        [Theory]
        [InlineData(ArenaWaveOutcome.Continue)]
        [InlineData(ArenaWaveOutcome.NextWave)]
        [InlineData(ArenaWaveOutcome.Timeout)]
        [InlineData(ArenaWaveOutcome.Victory)]
        public void Replay_MatchesStateAndLastOutcome(ArenaWaveOutcome outcome)
        {
            ArenaRecorder recorder = CreateRecorder();
            recorder.RecordFrame(11, ArenaWaveOutcome.Continue);
            recorder.RecordFrame(22, outcome);

            var verifier = new ArenaReplayVerifier(recorder);
            Assert.True(verifier.PushFrame(11, ArenaWaveOutcome.Continue));
            Assert.True(verifier.PushFrame(22, outcome));
            Assert.True(verifier.IsComplete);
            Assert.True(verifier.IsMatch);
        }

        [Theory]
        [InlineData(22, ArenaWaveOutcome.Continue)]
        [InlineData(23, ArenaWaveOutcome.Timeout)]
        public void Replay_FailsWhenTerminalStateOrOutcomeDiffers(long hash, ArenaWaveOutcome outcome)
        {
            ArenaRecorder recorder = CreateRecorder();
            recorder.RecordFrame(11, ArenaWaveOutcome.Continue);
            recorder.RecordFrame(22, ArenaWaveOutcome.Timeout);

            var verifier = new ArenaReplayVerifier(recorder);
            Assert.True(verifier.PushFrame(11, ArenaWaveOutcome.Continue));
            Assert.False(verifier.PushFrame(hash, outcome));
            Assert.True(verifier.IsComplete);
            Assert.False(verifier.IsMatch);
            Assert.Equal(1, verifier.FirstMismatchFrame);
        }

        private static ArenaRecorder CreateRecorder()
        {
            return new ArenaRecorder(new ArenaReplayScript(42, 1, new[] { new WaveSpec(2, 0.35f) }));
        }
    }
}
