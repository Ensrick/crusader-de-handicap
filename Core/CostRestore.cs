// Core/CostRestore.cs
//
// PURPOSE: Decides what to write back into one building-cost cell that an earlier mission's
//   Production Cost Scaling changed and did not restore (normally OnUnloadMap restores it; this
//   is the fallback that runs at the next mission start, before anything reads the table).
//
// WHY BOTH CASES WRITE:
//   SE's SetXCost writes two places: the game's cost table and the Unity-side cost table the
//   build panel reads. The Unity-side table is a static array the game fills once per process,
//   so a value this mod wrote there stays until something writes it again.
//   - The game cell still holds the value this mod wrote: nobody else touched it, so put the
//     base value back (both tables).
//   - The game cell holds something else (the game reset it, or another mod wrote it): keep
//     that value and write it again, which changes nothing in the game table and brings the
//     Unity-side table back in line with it.
//   - The mod never changed the cell (written == base): nothing to do.
//
// PURE LOGIC: no game types; unit tested in tests/CrusaderDEHandicap.Tests.
//
namespace CrusaderDEHandicap.Core
{
    internal static class CostRestore
    {
        /// <param name="baseValue">The value cached at the start of the earlier mission.</param>
        /// <param name="written">The last value this mod wrote into the cell.</param>
        /// <param name="current">The value the game cell holds now.</param>
        /// <param name="value">The value to write when the method returns true.</param>
        /// <returns>False when the mod never changed the cell, so nothing must be written.</returns>
        internal static bool TryGetRestoreValue(int baseValue, int written, int current, out int value)
        {
            if (written == baseValue)
            {
                value = current;
                return false;
            }

            value = current == written ? baseValue : current;
            return true;
        }
    }
}
