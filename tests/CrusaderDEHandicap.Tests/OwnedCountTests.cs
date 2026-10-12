using CrusaderDEHandicap.Core;
using Xunit;

namespace CrusaderDEHandicap.Tests
{
    public class OwnedCountTests
    {
        [Fact]
        public void Placement_InsideTheSpawnEvent_PriceOfThisPlacement()
        {
            // Measured: inside OnBuildingSpawn Post the new building is NeedsInit (not counted), and the game
            // charges after the event at the price then in the table: that price is for this placement.
            Assert.Equal(0, OwnedCount.BeforePlacement(counted: 0, newOneCounted: false));   // 1st: base price
            Assert.Equal(3, OwnedCount.BeforePlacement(counted: 3, newOneCounted: false));   // 4th: price for number 4
            Assert.Equal(3, OwnedCount.BeforePlacement(counted: 4, newOneCounted: true));    // already counted: not twice
        }

        [Fact]
        public void Placement_AfterTheCharge_NextPrice()
        {
            Assert.Equal(1, OwnedCount.AfterPlacement(counted: 0, newOneCounted: false, newOneInitializing: true));
            Assert.Equal(4, OwnedCount.AfterPlacement(counted: 4, newOneCounted: true, newOneInitializing: false));
            Assert.Equal(3, OwnedCount.AfterPlacement(counted: 3, newOneCounted: false, newOneInitializing: false)); // gone again
        }

        [Fact]
        public void Demolish_DeleteThenBulldoze_SubtractsOnce()
        {
            // Measured order of the game's demolish action: OnBuildingDelete Pre (still IsAlive), then
            // OnBuildingBulldoze Pre (already MarkedForDeletion, so no longer counted).
            int afterDelete = OwnedCount.AfterRemoval(counted: 4, removedOneCounted: true);
            int afterBulldoze = OwnedCount.AfterRemoval(counted: 3, removedOneCounted: false);
            Assert.Equal(3, afterDelete);
            Assert.Equal(3, afterBulldoze);
        }

        [Fact]
        public void NeverBelowZero()
        {
            Assert.Equal(0, OwnedCount.AfterRemoval(counted: 0, removedOneCounted: true));
            Assert.Equal(0, OwnedCount.BeforePlacement(counted: 0, newOneCounted: true));
        }
    }
}
