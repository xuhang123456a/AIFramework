using System;
using System.IO;
using AIFramework.Contracts.Cqe;
using AIFramework.Contracts.Meta;
using AIFramework.Contracts.Ports;
using AIFramework.Core.Cqe;
using AIFramework.Features.DailySignIn;
using AIFramework.Features.Inventory;
using Xunit;

namespace AIFramework.Adapters.Tests
{
    public sealed class SignInTransactionTests : IBinaryTableLoader, ITimeProvider,
        IEventHandler<DailySignInClaimedEvent>
    {
        private const int Reward = 4201;
        private const int Card = 9001;
        private int _claims;
        public DateTime UtcNow => new DateTime(2026, 11, 20, 8, 0, 0, DateTimeKind.Utc);
        public double ElapsedSeconds => 0;
        void IEventHandler<DailySignInClaimedEvent>.Handle(in DailySignInClaimedEvent evt) => _claims++;

        public byte[] Load(string tableName)
        {
            Assert.Equal("TbSignInReward", tableName);
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            writer.Write(7);
            for (int i = 1; i <= 7; i++)
            {
                writer.Write(i);
                writer.Write(Reward);
                writer.Write(1);
            }
            return stream.ToArray();
        }

        [Fact]
        public void RetroactiveClaim_CheckpointFailureRollsBackBothItemsAndAllowsRetry()
        {
            var bus = new CqeBus();
            var inventory = new InventoryHandler();
            bool fail = true;
            inventory.RestoreOnce(new[] { new InventoryEntrySnapshot(Card, 1) }, Array.Empty<string>(),
                (_, _) =>
                {
                    if (fail) throw new IOException("checkpoint unavailable");
                });
            inventory.Register(bus);
            var signIn = new SignInHandler(bus, this, this, inventory);
            signIn.Register(bus);
            bus.Subscribe(this);
            var claim = new RetroactiveSignInCommand(signIn.TodayDayIndex);
            Assert.Throws<IOException>(() => bus.Send(claim));
            Assert.Equal(1, inventory.GetCount(Card));
            Assert.Equal(0, inventory.GetCount(Reward));
            Assert.Equal(0, _claims);
            Assert.False(signIn.Snapshot.ClaimedDays[0]);

            fail = false;
            bus.Send(claim);
            Assert.Equal(0, inventory.GetCount(Card));
            Assert.Equal(1, inventory.GetCount(Reward));
            Assert.Equal(1, _claims);
            Assert.True(signIn.Snapshot.ClaimedDays[0]);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void RewardOverflow_DoesNotConsumeCardOrClaimDay_AndAllowsRetry(bool retroactive)
        {
            var bus = new CqeBus();
            var inventory = new InventoryHandler();
            inventory.Register(bus);
            var signIn = new SignInHandler(bus, this, this, inventory);
            signIn.Register(bus);
            bus.Subscribe(this);
            bus.Send(new GrantItemCommand(Card, 1, 1));
            bus.Send(new GrantItemCommand(Reward, int.MaxValue, 1));
            void Claim()
            {
                if (retroactive) bus.Send(new RetroactiveSignInCommand(signIn.TodayDayIndex));
                else bus.Send(new ClaimDailySignInCommand());
            }

            Claim();
            Assert.Equal(1, inventory.GetCount(Card));
            Assert.Equal(0, signIn.Snapshot.ClaimedCount);
            Assert.Equal(0, _claims);

            bus.Send(new ConsumeItemCommand(Reward, 1, 1));
            Claim();
            Claim();
            Assert.Equal(int.MaxValue, inventory.GetCount(Reward));
            Assert.Equal(retroactive ? 0 : 1, inventory.GetCount(Card));
            Assert.Equal(1, signIn.Snapshot.ClaimedCount);
            Assert.Equal(1, _claims);
        }
    }
}
