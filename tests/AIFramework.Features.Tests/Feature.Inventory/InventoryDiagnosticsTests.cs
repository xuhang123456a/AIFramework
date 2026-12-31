#nullable enable
using System;
using System.Collections.Generic;
using AIFramework.Contracts.Cqe;
using AIFramework.Contracts.Meta;
using AIFramework.Contracts.Ports;
using AIFramework.Contracts.Services;
using AIFramework.Core.Cqe;
using AIFramework.Core.Services;
using AIFramework.Features.Inventory;
using Xunit;

namespace AIFramework.Features.Tests.Inventory
{
    public sealed class InventoryDiagnosticsTests
    {
        [Fact]
        public void Execute_CommitReplayAndRollback_RecordOperationIdAndCorrelationId()
        {
            var time = new FixedTime();
            var correlation = new CorrelationContext();
            var diagnostics = new StructuredDiagnosticLogger(time, correlation, capacity: 32);
            var bus = new CqeBus(diagnostics);
            var inventory = new InventoryHandler(diagnostics);
            inventory.Register(bus);

            CorrelationId cid = correlation.NextId("shop");
            var opOk = new OperationId("tx:grant-1");
            var opFail = new OperationId("tx:consume-fail");

            using (correlation.BeginScope(cid))
            {
                bool committed = inventory.Execute(opOk, () => bus.Send(new GrantItemCommand(101, 5, reasonTagId: 1)), () => { });
                bool replayed = inventory.Execute(opOk, () => bus.Send(new GrantItemCommand(101, 5, reasonTagId: 1)), () => { });
                bool rolledBack = inventory.Execute(opFail, () => bus.Send(new ConsumeItemCommand(101, 999, reasonTagId: 1)), () => { });

                Assert.True(committed);
                Assert.False(replayed);
                Assert.False(rolledBack);
            }

            IReadOnlyList<DiagnosticLogEntry> chain = diagnostics.ExportByCorrelation(cid);
            Assert.Contains(chain, e => e.Category == "Inventory" && e.Code == "tx.commit" && e.OperationId == opOk);
            Assert.Contains(chain, e => e.Category == "Inventory" && e.Code == "tx.replay" && e.OperationId == opOk);
            Assert.Contains(chain, e => e.Category == "Inventory" && e.Code == "tx.rollback" && e.OperationId == opFail);
            Assert.All(chain, e => Assert.Equal(cid, e.CorrelationId));
        }

        private sealed class FixedTime : ITimeProvider
        {
            public double ElapsedSeconds => 1.0;
            public DateTime UtcNow => new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        }
    }
}
