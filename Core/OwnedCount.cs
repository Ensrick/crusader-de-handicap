// Core/OwnedCount.cs
//
// PURPOSE: How many buildings of a type the local player owns around a placement or a removal
//   (since 1.3.7). Production cost scaling counts the player's buildings in state IsAlive; the building
//   of the event itself is not always in that state when the Script Extender raises the event.
//
// MEASURED IN GAME (windowless self-test, game 2.8.2, SE v2.14.1, 2026-10-12, run selftest-20261012-135531):
//   - Placement (SE CreatePrefab, the player's placement function c_game_player_build_structure): inside
//     OnBuildingSpawn Post the new building is still in state NeedsInit, and the game charges the
//     placement AFTER that event, at the price then in the table (Woodcutter's huts at exponent 1: the
//     table showed 3, 6, 9 before huts 2, 3, 4 and the game charged 6, 9, 12). So the price set inside
//     the event is the price of THIS placement; the next placement's price can only be set once the
//     game has charged (OnBuildStructure Post, or the next game tick). Up to 1.3.6 the mod set it only
//     inside the event: the charge was right, but the build panel then showed the price just paid
//     instead of the next one (one building behind) until the next placement.
//   - Removal with the game's demolish action: OnBuildingDelete Pre comes first, building still IsAlive;
//     then OnBuildingBulldoze Pre, building already MarkedForDeletion. Up to 1.3.6 both subtracted one,
//     so after demolishing one of four the table showed the price for three buildings instead of four
//     (the next placement still recounted and was charged right).
//
// PURE LOGIC: unit tested in tests/CrusaderDEHandicap.Tests (OwnedCountTests.cs).
//
namespace CrusaderDEHandicap.Core
{
    internal static class OwnedCount
    {
        /// <summary>
        /// Owned BEFORE a placement, inside its OnBuildingSpawn Post: the counted buildings minus the new one
        /// when it already counts. The table must hold the price of this placement then.
        /// </summary>
        /// <param name="counted">The player's buildings of the type in state IsAlive.</param>
        /// <param name="newOneCounted">Whether the placed building is already in state IsAlive.</param>
        internal static int BeforePlacement(int counted, bool newOneCounted) =>
            Clamp(counted - (newOneCounted ? 1 : 0));

        /// <summary>
        /// Owned AFTER a placement, once the game has charged it: the counted buildings plus the new one while
        /// it is still being set up (NeedsInit). A building that is gone again is not added.
        /// </summary>
        /// <param name="counted">The player's buildings of the type in state IsAlive.</param>
        /// <param name="newOneCounted">Whether the placed building is in state IsAlive now.</param>
        /// <param name="newOneInitializing">Whether the placed building is in state NeedsInit now.</param>
        internal static int AfterPlacement(int counted, bool newOneCounted, bool newOneInitializing) =>
            Clamp(counted + (!newOneCounted && newOneInitializing ? 1 : 0));

        /// <summary>Owned after a removal: the counted buildings minus the removed one while it still counts.</summary>
        /// <param name="counted">The player's buildings of the type in state IsAlive.</param>
        /// <param name="removedOneCounted">Whether the building being removed is still in state IsAlive.</param>
        internal static int AfterRemoval(int counted, bool removedOneCounted) =>
            Clamp(counted - (removedOneCounted ? 1 : 0));

        private static int Clamp(int owned) => owned < 0 ? 0 : owned;
    }
}
