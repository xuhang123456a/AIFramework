#nullable enable
using System;
using AIFramework.Contracts.Gameplay;

namespace AIFramework.Core.Gameplay
{
    /// <summary>
    /// 零分配定长环形反馈缓冲：内核或桥接层在单次操作后写入纯值结构体反馈，
    /// 表现层按 FIFO 拉取并驱动飘字、评级、音效与演出队列。
    /// <para>
    /// <b>满队列策略</b>：容量耗尽时覆盖最旧的一条并累加 <see cref="DroppedCount"/>，
    /// 绝不在逻辑热路径上扩容或抛异常。
    /// </para>
    /// </summary>
    /// <typeparam name="TFeedback">纯值类型反馈载荷。</typeparam>
    public sealed class PresentationFeedbackBuffer<TFeedback> : IPresentationFeedbackSource<TFeedback>
        where TFeedback : struct
    {
        private readonly TFeedback[] _slots;
        private int _head;
        private int _count;
        private int _droppedCount;

        /// <summary>构造指定容量的定长反馈缓冲。</summary>
        /// <param name="capacity">缓冲槽位上限，必须大于 0。</param>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="capacity"/> 小于等于 0。</exception>
        public PresentationFeedbackBuffer(int capacity = 32)
        {
            if (capacity <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(capacity), capacity, "Feedback buffer capacity must be positive.");
            }

            _slots = new TFeedback[capacity];
        }

        /// <summary>缓冲容量上限。</summary>
        public int Capacity
        {
            get { return _slots.Length; }
        }

        /// <inheritdoc />
        public int PendingFeedbackCount
        {
            get { return _count; }
        }

        /// <summary>因缓冲满而被淘汰覆盖的反馈累计条数（诊断用）。</summary>
        public int DroppedCount
        {
            get { return _droppedCount; }
        }

        /// <summary>写入一条反馈；若缓冲已满则覆盖最旧的一条并累加 <see cref="DroppedCount"/>。</summary>
        public void Enqueue(in TFeedback feedback)
        {
            if (_count == _slots.Length)
            {
                _slots[_head] = feedback;
                _head++;
                if (_head == _slots.Length)
                {
                    _head = 0;
                }

                _droppedCount++;
                return;
            }

            int tail = _head + _count;
            if (tail >= _slots.Length)
            {
                tail -= _slots.Length;
            }

            _slots[tail] = feedback;
            _count++;
        }

        /// <inheritdoc />
        public bool TryDequeueFeedback(out TFeedback feedback)
        {
            if (_count == 0)
            {
                feedback = default;
                return false;
            }

            feedback = _slots[_head];
            _slots[_head] = default;
            _head++;
            if (_head == _slots.Length)
            {
                _head = 0;
            }

            _count--;
            return true;
        }

        /// <inheritdoc />
        public void ClearFeedback()
        {
            if (_count == 0)
            {
                return;
            }

            Array.Clear(_slots, 0, _slots.Length);
            _head = 0;
            _count = 0;
        }
    }
}
