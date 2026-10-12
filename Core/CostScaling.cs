// Core/CostScaling.cs
//
// PURPOSE: The per-cell decisions of Production Cost Scaling, kept apart from the Script Extender
//   adapter (Systems/ProductionCostSystem.cs) so they are unit tested without the game. A cell is
//   one material cost (wood, stone, iron, pitch or gold) of one building type in the game's
//   building cost table.
//
// RULES (since 1.3.3):
//   - Nothing is written while the scaled price equals the unscaled one: the next placement is the
//     first of its type, the exponent is 0, or the cell is 0. At the default config the mod never
//     writes the table at all.
//   - The unscaled price is the value the cell holds when the mod first writes it in a mission, not
//     a snapshot taken at map start, so a price another mod set before that moment is what gets
//     scaled.
//   - A cell is the mod's ("held") only while it still holds the mod's last value. If anything else
//     changed it since, that value becomes the cell's unscaled price and the mod scales from it.
//   - When the scaled price falls back to the unscaled one, the unscaled price is put back and the
//     cell is no longer held.
//   - Restores (map unload, next mission start, multiplayer detected) touch only held cells; which
//     value they write is Core/CostRestore.cs's rule.
//
// PURE LOGIC: no game, BepInEx or Script Extender types; unit tested in tests/CrusaderDEHandicap.Tests.
// No allocation: Plan runs from building events.
//
using System;

namespace CrusaderDEHandicap.Core
{
    /// <summary>The mod's state for one cost cell in the current mission.</summary>
    internal struct CostCell
    {
        internal bool Held;    // the mod wrote this cell and has not given it back
        internal int  Base;    // the unscaled price: the cell's value just before the mod's first write
        internal int  Written; // the last value the mod wrote
    }

    internal static class CostScaling
    {
        /// <summary>
        /// Price of placement number <paramref name="ordinal"/> of a type:
        /// baseCost * ordinal ^ exponent, truncated to an int (the formula since 1.0). A base of 0 or
        /// less, an ordinal of 1 or less, and an exponent that is not above 0 (NaN included) leave the
        /// base unchanged.
        /// </summary>
        internal static int Scale(int baseCost, int ordinal, double exponent)
        {
            if (baseCost <= 0 || ordinal <= 1 || !(exponent > 0)) return baseCost;
            double scaled = baseCost * Math.Pow(ordinal, exponent);
            return scaled >= int.MaxValue ? int.MaxValue : (int)scaled;
        }

        /// <summary>
        /// Decides one cell for "the next placement of this type is number <paramref name="ordinal"/>".
        /// Updates <paramref name="cell"/> as if the write succeeds; the caller restores the previous
        /// state when the write does not land.
        /// </summary>
        /// <param name="current">The value the cell holds now.</param>
        /// <param name="value">The value to write when the method returns true.</param>
        /// <returns>True when the cell must be written.</returns>
        internal static bool Plan(ref CostCell cell, int current, int ordinal, double exponent, out int value)
        {
            if (cell.Held && current != cell.Written)
                cell.Held = false; // changed by someone else since: their value is the unscaled price now

            if (!cell.Held)
            {
                value = Scale(current, ordinal, exponent);
                if (value == current) return false; // nothing to scale: write nothing
                cell.Held    = true;
                cell.Base    = current;
                cell.Written = value;
                return true;
            }

            value = Scale(cell.Base, ordinal, exponent);
            if (value == cell.Base)
            {
                cell.Held = false; // back to the unscaled price: put it back and give the cell up
                return true;       // the cell holds Written, which differs from Base
            }
            if (value == cell.Written) return false;
            cell.Written = value;
            return true;
        }

        /// <summary>
        /// Gives a held cell back (map unload, next mission start, multiplayer detected). A cell the
        /// mod does not hold is never written. Afterwards the cell is not held.
        /// </summary>
        /// <param name="current">The value the cell holds now.</param>
        /// <param name="value">The value to write when the method returns true (Core/CostRestore.cs).</param>
        internal static bool Release(ref CostCell cell, int current, out int value)
        {
            if (!cell.Held)
            {
                value = current;
                return false;
            }
            cell.Held = false;
            return CostRestore.TryGetRestoreValue(cell.Base, cell.Written, current, out value);
        }
    }
}
