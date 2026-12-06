#nullable enable
using System;

namespace AIFramework.Features.Arena
{
    /// <summary>把宿主提供的耗时换算成竞技场逻辑步，积压留给后续更新。</summary>
    public struct ArenaStepClock
    {
        private const float DefaultStepSeconds = 1f / 60f;
        private const int MaxStepsPerUpdate = 8;

        private readonly float _stepSeconds;
        private double _pendingSeconds;

        public ArenaStepClock(float stepSeconds)
        {
            _stepSeconds = stepSeconds > 0f && !float.IsInfinity(stepSeconds) ? stepSeconds : DefaultStepSeconds;
            _pendingSeconds = 0;
        }

        public float StepSeconds => _stepSeconds > 0f ? _stepSeconds : DefaultStepSeconds;

        public int Consume(float elapsedSeconds)
        {
            if (!(elapsedSeconds > 0f) || float.IsInfinity(elapsedSeconds))
            {
                return 0;
            }

            _pendingSeconds += elapsedSeconds;
            double stepSeconds = StepSeconds;
            int steps = (int)Math.Min(_pendingSeconds / stepSeconds, MaxStepsPerUpdate);
            _pendingSeconds -= steps * stepSeconds;
            return steps;
        }
    }
}
