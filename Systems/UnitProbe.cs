// Systems/UnitProbe.cs
//
// PURPOSE: Reads the few facts army upkeep needs about one unit slot, in one pass and without
//   allocating, into a Core.UnitSnapshot (pure data the rules in Core/UpkeepRules.cs decide on),
//   and lists the unit slot ids into a reused list.
//
// SOURCE (SE v2.14.1): GameUnitManagerAPI.IsValidId and TryGetUnitById (GameUnitManagerAPI.cs:689-695,
//   485-499) give the slot pointer. Alive and Dead are SE's own UnitPredicates.IsAlive / IsDead
//   (GameUnitManagerAPI.cs:1870-1871), so they follow whatever the installed SE counts as alive;
//   Dead also covers an empty slot (AliveState None). Type and GlobalId are the named GameUnit
//   members r_UnitChimp and r_GlobalId (Interop/GameUnit.cs:56, 61); the owner comes from
//   GetOwner (GameUnitManagerAPI.cs:750-758). IsValidId is checked first because TryGetUnitById
//   logs an error for an out-of-range id.
//
// SE VERSIONS: the plugin supports SE 2.8.0 and newer. Only members with the same name and type in
//   every version from v2.8.0 to v2.14.1 are touched directly (r_AliveState, r_UnitChimp,
//   r_GlobalId; checked against the SE tags). r_ControllableForPlayerId changed from byte to UInt16
//   in 2.14.0 and r_IsKilledByProjectile has its name only since 2.14.0, so they are read through
//   GetOwner and the predicates instead (2.8.0: GameUnitManagerAPI.cs:1706-1709).
//
// AI AGENT NOTES:
// - NoInlining: if a future SE renames one of these members, the exception is raised here, inside
//   the caller's try/catch, and not while the caller is being compiled.
// - Read-only. Callable from any thread; a read racing the simulation sees either value of a field.
//
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using SHCDESE.API;
using SHCDESE.Interop;
using SHCDESE.Interop.Enums;
using CrusaderDEHandicap.Core;

namespace CrusaderDEHandicap.Systems
{
    internal static unsafe class UnitProbe
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static UnitSnapshot Read(int unitId)
        {
            UnitSnapshot s = default(UnitSnapshot);
            GameUnitManagerAPI api = Plugin.UnitApi;
            if (api == null || !api.IsValidId(unitId)) return s;

            GameUnit* unit;
            if (!api.TryGetUnitById(unitId, out unit) || unit == null) return s;

            AliveState state = unit->r_AliveState;

            s.Valid    = true;
            s.Alive    = GameUnitManagerAPI.UnitPredicates.IsAlive(in *unit);
            s.Dead     = state == AliveState.None || GameUnitManagerAPI.UnitPredicates.IsDead(in *unit);
            s.UnitType = (int)unit->r_UnitChimp;
            s.GlobalId = (int)unit->r_GlobalId;
            s.Owner    = api.GetOwner(unitId);
            return s;
        }

        /// <summary>
        /// Fills <paramref name="ids"/> with the one-based id of every unit slot, without allocating
        /// once the list has grown to the unit array size (SE's struct query without a predicate:
        /// GameUnitManagerAPI.cs:1816-1819, Interop/Query/GameStructQuery.cs:83-93). Callers filter
        /// with Read: they need the slots in a transient state too, which GetAllAliveUnits
        /// (GameUnitManagerAPI.cs:656-661, a list and an array per call) leaves out.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void FillAllUnitIds(List<int> ids)
        {
            Plugin.UnitApi.QueryUnits().ToIdList(ids);
        }
    }
}
