using System;
using CrusaderDEHandicap.Core;
using Xunit;

namespace CrusaderDEHandicap.Tests
{
    public class CostScalingTests
    {
        // The game's cost cell, written only through Apply/Restore below (the adapter's sequence:
        // plan from the current value, write when told to).
        private sealed class Table
        {
            internal int Value;
            internal int Writes;
            internal CostCell Cell;

            internal Table(int value) { Value = value; }

            internal void Apply(int ordinal, double exp)
            {
                int v;
                if (CostScaling.Plan(ref Cell, Value, ordinal, exp, out v)) { Value = v; Writes++; }
            }

            internal void Restore()
            {
                int v;
                if (CostScaling.Release(ref Cell, Value, out v)) { Value = v; Writes++; }
            }
        }

        // --- Scale: the 1.0 formula ---

        [Theory]
        [InlineData(20, 2, 1.0, 40)]
        [InlineData(20, 3, 2.0, 180)]
        [InlineData(20, 2, 1.5, 56)]   // 56.57 truncated, as since 1.0
        [InlineData(15, 4, 1.5, 120)]
        [InlineData(7, 3, 0.5, 12)]    // 12.12 truncated
        public void Scale_MatchesTheFormula(int baseCost, int ordinal, double exp, int expected)
        {
            Assert.Equal(expected, CostScaling.Scale(baseCost, ordinal, exp));
            Assert.Equal((int)(baseCost * Math.Pow(ordinal, exp)), CostScaling.Scale(baseCost, ordinal, exp));
        }

        [Theory]
        [InlineData(20, 1, 2.0)]        // first placement
        [InlineData(20, 5, 0.0)]        // exponent 0: flat
        [InlineData(0, 5, 2.0)]         // nothing to scale
        [InlineData(-3, 5, 2.0)]
        [InlineData(20, 0, 2.0)]
        [InlineData(20, 5, double.NaN)] // never scales on a bad exponent
        [InlineData(20, 5, -1.0)]
        public void Scale_UnchangedWhenTheScaleIsOne(int baseCost, int ordinal, double exp)
        {
            Assert.Equal(baseCost, CostScaling.Scale(baseCost, ordinal, exp));
        }

        [Fact]
        public void Scale_SaturatesAtIntMax()
        {
            Assert.Equal(int.MaxValue, CostScaling.Scale(1000, 1000, 5.0));
            Assert.Equal(int.MaxValue, CostScaling.Scale(1000, 2, double.PositiveInfinity));
        }

        // --- Plan: write nothing at scale 1 ---

        [Fact]
        public void DefaultConfig_NeverWrites_AnotherModsValueStays()
        {
            // FWP-U-32 acceptance: BuildingCosts sets Mill wood 5, Handicap at defaults (exponent 0).
            var t = new Table(5);
            for (int ordinal = 1; ordinal <= 6; ordinal++) t.Apply(ordinal, 0.0);
            for (int ordinal = 6; ordinal >= 1; ordinal--) t.Apply(ordinal, 0.0);
            t.Restore();
            Assert.Equal(5, t.Value);
            Assert.Equal(0, t.Writes);
            Assert.False(t.Cell.Held);
        }

        [Fact]
        public void FirstPlacementOfAType_WritesNothing()
        {
            var t = new Table(20);
            t.Apply(1, 2.0);
            Assert.Equal(0, t.Writes);
            Assert.False(t.Cell.Held);
        }

        [Fact]
        public void ZeroCell_IsNeverWritten()
        {
            var t = new Table(0);
            t.Apply(4, 2.0);
            t.Restore();
            Assert.Equal(0, t.Writes);
        }

        // --- Plan: scale from the value at the first write ---

        [Fact]
        public void FirstWrite_ScalesTheCurrentValue()
        {
            var t = new Table(5); // another mod's price, set before the mod's first write
            t.Apply(2, 1.0);
            Assert.Equal(10, t.Value);
            Assert.True(t.Cell.Held);
            Assert.Equal(5, t.Cell.Base);
            Assert.Equal(10, t.Cell.Written);
        }

        [Fact]
        public void LaterWrites_ScaleFromTheUnscaledValue_NotCompounding()
        {
            var t = new Table(20);
            t.Apply(2, 1.0);
            t.Apply(3, 1.0);
            t.Apply(4, 1.0);
            Assert.Equal(80, t.Value);
            t.Apply(2, 1.0); // two demolished
            Assert.Equal(40, t.Value);
            Assert.Equal(20, t.Cell.Base);
        }

        [Fact]
        public void SameValueAgain_WritesNothing()
        {
            var t = new Table(20);
            t.Apply(3, 1.0);
            int writes = t.Writes;
            t.Apply(3, 1.0);
            Assert.Equal(writes, t.Writes);
        }

        [Fact]
        public void BackToTheFirstPlacement_PutsTheUnscaledValueBack_AndGivesTheCellUp()
        {
            var t = new Table(20);
            t.Apply(3, 1.0);
            t.Apply(1, 1.0); // every building of the type demolished
            Assert.Equal(20, t.Value);
            Assert.False(t.Cell.Held);
            int writes = t.Writes;
            t.Restore(); // nothing held: nothing to restore
            Assert.Equal(writes, t.Writes);
        }

        [Fact]
        public void ExponentSetToZeroMidMission_PutsTheUnscaledValueBack()
        {
            var t = new Table(20);
            t.Apply(3, 2.0);
            Assert.Equal(180, t.Value);
            t.Apply(4, 0.0);
            Assert.Equal(20, t.Value);
            Assert.False(t.Cell.Held);
        }

        // --- Plan: another writer's value ---

        [Fact]
        public void ValueChangedBySomeoneElse_BecomesTheNewUnscaledValue()
        {
            var t = new Table(20);
            t.Apply(2, 1.0);
            Assert.Equal(40, t.Value);
            t.Value = 5; // another mod writes its price mid-mission
            t.Apply(3, 1.0);
            Assert.Equal(15, t.Value);
            Assert.Equal(5, t.Cell.Base);
            t.Restore();
            Assert.Equal(5, t.Value); // the other mod's price, not 20
        }

        [Fact]
        public void ValueChangedBySomeoneElse_AtScaleOne_IsLeftAlone()
        {
            var t = new Table(20);
            t.Apply(2, 1.0);
            t.Value = 7;
            int writes = t.Writes;
            t.Apply(1, 1.0);
            Assert.Equal(7, t.Value);
            Assert.Equal(writes, t.Writes);
            Assert.False(t.Cell.Held);
        }

        // --- Release: restore only what the mod holds ---

        [Fact]
        public void Release_NotHeld_WritesNothing()
        {
            var cell = new CostCell();
            int value;
            Assert.False(CostScaling.Release(ref cell, 33, out value));
            Assert.Equal(33, value);
        }

        [Fact]
        public void Release_HeldAndUntouched_PutsTheUnscaledValueBack()
        {
            var t = new Table(20);
            t.Apply(3, 1.0);
            t.Restore();
            Assert.Equal(20, t.Value);
            Assert.False(t.Cell.Held);
        }

        [Fact]
        public void Release_HeldButChangedSince_KeepsTheOtherValue()
        {
            // Core/CostRestore.cs: the current value is written again (no change in the game table;
            // brings the build panel's table in line).
            var cell = new CostCell { Held = true, Base = 20, Written = 60 };
            int value;
            Assert.True(CostScaling.Release(ref cell, 9, out value));
            Assert.Equal(9, value);
            Assert.False(cell.Held);
        }

        [Fact]
        public void Release_Twice_SecondIsANoOp()
        {
            var t = new Table(20);
            t.Apply(2, 2.0);
            t.Restore();
            int writes = t.Writes;
            t.Restore();
            Assert.Equal(writes, t.Writes);
        }

        // --- The adapter's "write did not land" rule ---

        [Fact]
        public void FailedWrite_PreviousStateKept_NoCompounding()
        {
            // ProductionCostSystem keeps the cell's previous state when a write does not land.
            var t = new Table(20);
            t.Apply(2, 1.0); // 40, held
            CostCell before = t.Cell;
            int v;
            Assert.True(CostScaling.Plan(ref t.Cell, t.Value, 3, 1.0, out v));
            Assert.Equal(60, v);
            t.Cell = before; // the write of 60 did not land: the table still holds 40
            t.Apply(3, 1.0);
            Assert.Equal(60, t.Value);
            Assert.Equal(20, t.Cell.Base); // still scaled from 20, not from 40
        }
    }
}
