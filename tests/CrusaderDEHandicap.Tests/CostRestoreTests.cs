using CrusaderDEHandicap.Core;
using Xunit;

namespace CrusaderDEHandicap.Tests
{
    public class CostRestoreTests
    {
        [Fact]
        public void CellNeverChanged_WritesNothing()
        {
            int value;
            Assert.False(CostRestore.TryGetRestoreValue(baseValue: 20, written: 20, current: 20, value: out value));
            Assert.False(CostRestore.TryGetRestoreValue(baseValue: 20, written: 20, current: 5, value: out value)); // another mod's value stays
        }

        [Fact]
        public void OurValueSurvived_PutsBaseBack()
        {
            int value;
            Assert.True(CostRestore.TryGetRestoreValue(baseValue: 20, written: 80, current: 80, value: out value));
            Assert.Equal(20, value);
        }

        [Fact]
        public void GameOrAnotherModChangedTheCell_KeepsTheirValue()
        {
            // Rewriting the current value changes nothing in the game table and brings the
            // Unity-side display table (which only SE writes) back in line with it.
            int value;
            Assert.True(CostRestore.TryGetRestoreValue(baseValue: 20, written: 80, current: 20, value: out value));
            Assert.Equal(20, value);
            Assert.True(CostRestore.TryGetRestoreValue(baseValue: 20, written: 80, current: 35, value: out value));
            Assert.Equal(35, value);
        }

        [Fact]
        public void ScaledDownToZero_IsRestored()
        {
            int value;
            Assert.True(CostRestore.TryGetRestoreValue(baseValue: 10, written: 0, current: 0, value: out value));
            Assert.Equal(10, value);
        }
    }
}
