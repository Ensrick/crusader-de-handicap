// Core/RegistrationBuilder.cs
//
// PURPOSE: Builds a mission's army upkeep registrations from the units present now, so that every
//   mission-state build gives the same result however often it runs for the same mission (a
//   single-player save load builds at SE OnLoadSave Post, and again at OnPostLoad if its state was
//   torn down in between; a hypothetical OnStartMap on the same load would build once more). For
//   each present unit slot:
//   - an alive upkeep unit of the local player is registered at the loaded save's month for the
//     same GlobalId and type, else at the month an earlier build of the same mission gave the same
//     slot, else at the current month (UpkeepRules.ResolveMonth);
//   - a local unit in a transient state keeps the registration it has (the caller leaves the save's
//     record readable for the monthly pass, which gives a unit no build could match its saved month);
//   - everything else is left out, so registrations of gone units disappear.
//
// PURE LOGIC: no game, BepInEx or Script Extender types; unit tested in tests/CrusaderDEHandicap.Tests.
// Allocation-free after warm-up (the caller owns and reuses the dictionaries).
//
using System.Collections.Generic;

namespace CrusaderDEHandicap.Core
{
    internal sealed class RegistrationBuilder
    {
        private readonly Dictionary<int, Registration> _scratch;
        private Dictionary<int, Registration> _live;
        private UpkeepRecord _record;
        private int _localPlayerId;
        private uint _currentMonth;

        internal int FromSave;
        internal int Kept;
        internal int Fresh;

        internal RegistrationBuilder(Dictionary<int, Registration> scratch)
        {
            _scratch = scratch;
        }

        internal void Begin(Dictionary<int, Registration> live, UpkeepRecord record, int localPlayerId, uint currentMonth)
        {
            _scratch.Clear();
            _live = live;
            _record = record;
            _localPlayerId = localPlayerId;
            _currentMonth = currentMonth;
            FromSave = Kept = Fresh = 0;
        }

        /// <param name="isUpkeepType">Whether <paramref name="u"/>.UnitType is an upkeep unit type.</param>
        internal void Add(int unitId, UnitSnapshot u, bool isUpkeepType)
        {
            if (!u.Valid || u.Dead) return;

            Registration live;
            if (!UpkeepRules.IsRegistrable(u, _localPlayerId, isUpkeepType))
            {
                if (!UpkeepRules.IsTransientLocal(u, _localPlayerId)) return;
                if (_live.TryGetValue(u.GlobalId, out live) && live.UnitId == unitId)
                {
                    _scratch[u.GlobalId] = live;
                    Kept++;
                }
                return;
            }

            bool hasLive = _live.TryGetValue(u.GlobalId, out live);
            MonthSource source;
            uint month = UpkeepRules.ResolveMonth(_record, hasLive, live, unitId, u.GlobalId, u.UnitType, _currentMonth, out source);
            _scratch[u.GlobalId] = new Registration { UnitId = unitId, Month = month, UnitType = u.UnitType };

            if (source == MonthSource.Save) FromSave++;
            else if (source == MonthSource.Kept) Kept++;
            else Fresh++;
        }

        /// <summary>Replaces the live registrations with the built ones.</summary>
        internal void Commit()
        {
            _live.Clear();
            foreach (KeyValuePair<int, Registration> kv in _scratch)
                _live[kv.Key] = kv.Value;
            _scratch.Clear();
            _live = null;
            _record = null;
        }
    }
}
