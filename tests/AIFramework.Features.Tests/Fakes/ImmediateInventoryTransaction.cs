using System;
using AIFramework.Contracts.Meta;

namespace AIFramework.Features.Tests.Fakes
{
    internal sealed class ImmediateInventoryTransaction : IInventoryTransaction
    {
        public bool Execute(OperationId operationId, Action commands, Action committed)
        {
            commands();
            committed();
            return true;
        }
    }
}
