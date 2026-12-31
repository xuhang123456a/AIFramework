using System;
using AIFramework.Contracts.Cqe;
using AIFramework.Core.Ui;
using AIFramework.Features.ActivitySchedule;
using Xunit;

namespace AIFramework.Features.Tests.ActivitySchedule
{
    // 仅用于组合验收。使用活动专属队列，不能消费大厅中其他来源的弹窗。
    public sealed class ActivityPopupFlowTests
    {
        private sealed class PopupHost : IDisposable,
            IEventHandler<ActivityOpenedEvent>, IEventHandler<ActivityClosedEvent>
        {
            private readonly ActivityScheduleHarness _schedule;
            private readonly PopupQueue _queue = new PopupQueue();
            private object? _current;
            private int _loadingId;
            private bool _disposed;

            internal PopupHost(ActivityScheduleHarness schedule)
            {
                _schedule = schedule;
                schedule.Bus.Subscribe<ActivityOpenedEvent>(this);
                schedule.Bus.Subscribe<ActivityClosedEvent>(this);
            }

            public void Handle(in ActivityOpenedEvent evt) => _queue.Enqueue(evt.ActivityId, 0);
            public void Handle(in ActivityClosedEvent evt)
            {
                _queue.Remove(evt.ActivityId);
                if (_loadingId == evt.ActivityId) _current = null;
            }

            internal Action? PrepareNext(Action<int> show)
            {
                if (_disposed) throw new ObjectDisposedException(nameof(PopupHost));
                _current = null;
                var snapshot = _schedule.TickAndQuery();
                while (_queue.TryDequeue(out int id))
                {
                    if (!ActivityScheduleHarness.StateOf(snapshot, id).IsOpen) continue;
                    var ticket = new object();
                    _loadingId = id;
                    _current = ticket;
                    return () =>
                    {
                        if (!ReferenceEquals(_current, ticket)) return;
                        _current = null;
                        if (ActivityScheduleHarness.StateOf(_schedule.TickAndQuery(), id).IsOpen)
                            show(id);
                    };
                }
                return null;
            }

            public void Dispose()
            {
                _disposed = true;
                _current = null;
                _queue.Clear();
                _schedule.Bus.Unsubscribe<ActivityOpenedEvent>(this);
                _schedule.Bus.Unsubscribe<ActivityClosedEvent>(this);
            }
        }

        private static ActivityScheduleHarness CreateSchedule()
        {
            int now = ActivityScheduleHarness.OffsetSeconds(0);
            return ActivityScheduleHarness.Create(ActivityScheduleTableStub.WithRows(
                new ActivityScheduleRowSpec(1, "A", now, now + 10, 0, 1, 0),
                new ActivityScheduleRowSpec(2, "B", now, now + 20, 0, 2, 0)));
        }

        [Fact]
        public void ExpiredWhileQueued_SkipsFirstAndShowsNextOnlyOnce()
        {
            var schedule = CreateSchedule();
            using var host = new PopupHost(schedule);
            schedule.Tick();
            schedule.AdvanceSeconds(10);
            Assert.Equal(2, schedule.Query().OpenCount);
            var shown = new System.Collections.Generic.List<int>();
            Action ready = host.PrepareNext(shown.Add)!;
            ready();
            ready();
            Assert.Equal(new[] { 2 }, shown);
            Assert.Null(host.PrepareNext(shown.Add));
        }

        [Fact]
        public void RotationTakeover_RejectsEarlierLoadEvenIfWindowHasNotEnded()
        {
            int now = ActivityScheduleHarness.OffsetSeconds(0);
            var schedule = ActivityScheduleHarness.Create(ActivityScheduleTableStub.WithRows(
                new ActivityScheduleRowSpec(1, "A", now, now + 60, 0, 1, 1),
                new ActivityScheduleRowSpec(2, "B", now + 10, now + 20, 0, 1, 2)));
            using var host = new PopupHost(schedule);
            var shown = new System.Collections.Generic.List<int>();
            Action old = host.PrepareNext(shown.Add)!;
            schedule.AdvanceSeconds(10);
            schedule.Tick();
            schedule.AdvanceSeconds(10);
            schedule.Tick();
            old();
            Assert.Empty(shown);
            host.PrepareNext(shown.Add)!();
            Assert.Equal(new[] { 1 }, shown);
        }

        [Fact]
        public void ExpiredDuringLoad_AndDestroyedHost_IgnoreLateCallbacks()
        {
            var schedule = CreateSchedule();
            using var host = new PopupHost(schedule);
            int shown = 0;
            Action first = host.PrepareNext(_ => shown++)!;
            schedule.AdvanceSeconds(10);
            first();
            Action second = host.PrepareNext(_ => shown++)!;
            host.Dispose();
            second();
            Assert.Equal(0, shown);
        }
    }
}
