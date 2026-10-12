// Systems/UnitProbe.cs
//
// PURPOSE: Reads the few fields army upkeep needs from one unit slot, in one pass and without
//   allocating, into a Core.UnitSnapshot (pure data the rules in Core/UpkeepRules.cs decide on),
//   and lists the unit slot ids into a reused list.
//
// SOURCE (SE v2.14.1): GameUnitManagerAPI.IsValidId and TryGetUnitById (GameUnitManagerAPI.cs:689-695,
//   485-499) give the slot pointer; the fields are SE's named GameUnit members (Interop/GameUnit.cs:
//   55, 56, 60, 61, 209: r_AliveState, r_UnitChimp, r_ControllableForPlayerId, r_GlobalId,
//   r_IsKilledByProjectile). Alive and Dead follow SE's own UnitPredicates.IsAlive / IsDead
//   (GameUnitManagerAPI.cs:1870-1871); Dead also covers an empty slot (AliveState None).
//   IsValidId is checked first because TryGetUnitById logs an error for an out-of-range id.
//
// AI AGENT NOTES:
// - NoInlining: if a future SE renames one of these fields, the MissingFieldException is raised
//   here, inside the caller's try/catch, and not while the caller is being compiled.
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
            bool killedByProjectile = unit->r_IsKilledByProjectile != 0;

            s.Valid    = true;
            s.Alive    = state == AliveState.IsAlive && !killedByProjectile;
            s.Dead     = state == AliveState.None || state == AliveState.MarkedForDeletion || killedByProjectile;
            s.UnitType = (int)unit->r_UnitChimp;
            s.GlobalId = (int)unit->r_GlobalId;
            s.Owner    = unit->r_ControllableForPlayerId;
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
