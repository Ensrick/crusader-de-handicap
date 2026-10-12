// Core/UpkeepRules.cs
//
// PURPOSE: The pure decisions of army upkeep, kept apart from the Script Extender adapter
//   (Systems/ArmyUpkeepSystem.cs, Systems/UnitProbe.cs) so they are unit tested without the game:
//   - IsDue:         is a registered unit billed this month (grace period, billing interval)?
//   - IsRegistrable: is an alive unit one that army upkeep tracks?
//   - ResolveMonth:  which month a unit is registered at when a mission's state is built, or when
//                    the monthly pass finds it unregistered.
//   - Settle:        what a pending recruit, disband or spawn turns into once the game has finished it.
//   - Classify:      what the monthly pass does with one registration.
//   - AdvanceMonth:  is a month billed when the date is seen (the mission's first month never is).
//
// IDENTITY: a registration is keyed by the unit's GlobalId and remembers the unit's slot id
//   (UnitId) and type. A unit only counts as the registered one while its slot still holds that
//   GlobalId, owner and type, so a reused slot never inherits an older registration month.
//
// PURE LOGIC: no game, BepInEx or Script Extender types; unit tested in tests/CrusaderDEHandicap.Tests.
// No allocation: these run from per-tick and per-event handlers.
//
namespace CrusaderDEHandicap.Core
{
    /// <summary>What Systems/UnitProbe.cs read from one unit slot.</summary>
    internal struct UnitSnapshot
    {
        internal bool Valid;    // the id names a slot of the unit array
        internal bool Alive;    // SE UnitPredicates.IsAlive: AliveState IsAlive and not killed by a projectile
        internal bool Dead;     // empty slot, AliveState MarkedForDeletion, or killed by a projectile
        internal int  UnitType; // eChimps value
        internal int  GlobalId;
        internal int  Owner;
    }

    /// <summary>One registered unit of the current mission.</summary>
    internal struct Registration
    {
        internal int  UnitId;   // slot id when registered
        internal uint Month;    // absolute month (year * 12 + month); 0 = date was unknown, set at the next month pass
        internal int  UnitType; // eChimps value when registered
    }

    internal enum PendingKind : byte
    {
        Spawn,    // SE OnUnitCreate: a unit created on the map; registered once alive
        Recruit,  // SE OnUnitTransition from a recruitment building; registered when the slot's type changes
        Disband,  // SE OnUnitTransition Disband; unregistered when the slot's type changes
    }

    /// <summary>A unit event waiting for the game to finish it (checked once per game tick).</summary>
    internal struct PendingUnit
    {
        internal int UnitId;
        internal int GlobalId;  // read when the event was raised; 0 = not assigned yet (identity by slot and owner)
        internal int Owner;     // read when the event was raised
        internal int FromType;  // the slot's type when the event was raised
        internal PendingKind Kind;
        internal int Age;       // game ticks waited so far
    }

    internal enum SettleOutcome
    {
        Wait,             // not finished yet: check again next tick
        Register,         // register now (replaces an older registration of the same GlobalId)
        RegisterIfAbsent, // register now unless already registered (spawn)
        Unregister,       // the unit is no longer an upkeep unit
        Drop,             // the unit is gone, changed hands, or the wait timed out
    }

    internal enum BillAction
    {
        Evaluate, // the registered unit is still there: apply the grace/interval rule
        Skip,     // the unit is in a transient state: keep the registration, no bill this month
        Rebase,   // keep the unit, register it again at the current month (type changed, or month unknown)
        Remove,   // the unit is gone: drop the registration
    }

    internal enum MonthSource
    {
        Save,    // the record read from the loaded save
        Kept,    // an earlier build of the same save load
        Current, // registered at the current month
    }

    internal static class UpkeepRules
    {
        /// <summary>
        /// A pending recruit or disband whose slot type has not changed after this many game ticks
        /// is dropped (the purchase did not go through). Recruits take a few dozen unit updates.
        /// </summary>
        internal const int MaxSettleTicks = 3000;

        /// <summary>
        /// An alive upkeep unit of the local player with a GlobalId: registered when a mission's state
        /// is built, and by the monthly pass when it has no registration yet.
        /// </summary>
        internal static bool IsRegistrable(UnitSnapshot u, int localPlayerId, bool isUpkeepType) =>
            u.Valid && u.Alive && isUpkeepType && u.Owner == localPlayerId && u.GlobalId != 0;

        /// <summary>
        /// A unit of the local player in a transient state (neither alive nor dead, for example the
        /// last update of a recruitment): it keeps an existing registration, and a save's month for
        /// it is kept until it is alive again.
        /// </summary>
        internal static bool IsTransientLocal(UnitSnapshot u, int localPlayerId) =>
            u.Valid && !u.Alive && !u.Dead && u.Owner == localPlayerId && u.GlobalId != 0;

        /// <summary>Months between registration and now; 0 when the registration is in the future.</summary>
        internal static uint MonthsAlive(uint currentMonth, uint registeredMonth) =>
            currentMonth >= registeredMonth ? currentMonth - registeredMonth : 0u;

        /// <summary>
        /// Billing rule (unchanged since 1.0): nothing during the first <paramref name="grace"/> months,
        /// then every <paramref name="period"/> months counted from the end of the grace period.
        /// </summary>
        internal static bool IsDue(uint monthsAlive, int grace, int period)
        {
            if (grace < 0) grace = 0;
            if (monthsAlive < (uint)grace) return false;
            if (period <= 1) return true;
            return (monthsAlive - (uint)grace) % (uint)period == 0;
        }

        /// <summary>
        /// Registration month for an alive unit when a mission's state is built: the loaded save's
        /// month for the same GlobalId and type, else an earlier build's month for the same slot,
        /// GlobalId and type (a second build of the same save load), else the current month. A month
        /// later than the current date is never used (it belongs to another mission).
        /// </summary>
        internal static uint ResolveMonth(UpkeepRecord record, bool hasLive, Registration live,
                                          int unitId, int globalId, int unitType, uint currentMonth,
                                          out MonthSource source)
        {
            UpkeepRecordEntry saved;
            if (record != null && record.Entries.TryGetValue(globalId, out saved)
                && Usable(saved.Month, saved.UnitType, unitType, currentMonth))
            {
                source = MonthSource.Save;
                return saved.Month;
            }
            if (hasLive && live.UnitId == unitId && Usable(live.Month, live.UnitType, unitType, currentMonth))
            {
                source = MonthSource.Kept;
                return live.Month;
            }
            source = MonthSource.Current;
            return currentMonth;
        }

        /// <summary>The loaded save's last billed month, when it is not later than the current date; else 0.</summary>
        internal static uint ResolveLastBilled(UpkeepRecord record, uint currentMonth)
        {
            if (record == null) return 0;
            uint m = record.LastBilledAbsMonth;
            return m != 0 && m <= currentMonth ? m : 0u;
        }

        /// <summary>
        /// The month clock (since 1.3.5, FWP-F-07). <paramref name="lastBilled"/> is the month last
        /// billed in this mission, 0 when the mission has no baseline yet. The first date seen in a
        /// mission only becomes the baseline: the month a mission starts in is never billed. After
        /// that each month other than the last billed one is billed once (a date that goes back, set
        /// by a script, is billed too, as before).
        /// </summary>
        /// <param name="currentMonth">Absolute month now; 0 = no date (no map), which changes nothing.</param>
        /// <returns>True when <paramref name="currentMonth"/> is billed now.</returns>
        internal static bool AdvanceMonth(ref uint lastBilled, uint currentMonth)
        {
            if (currentMonth == 0) return false;
            if (lastBilled == 0)
            {
                lastBilled = currentMonth; // baseline
                return false;
            }
            if (currentMonth == lastBilled) return false;
            lastBilled = currentMonth;
            return true;
        }

        private static bool Usable(uint month, int savedType, int unitType, uint currentMonth) =>
            month != 0 && savedType == unitType && month <= currentMonth;

        /// <summary>
        /// Decides a pending unit event after the game has run (once per game tick). Ages the entry
        /// when it has to wait.
        /// </summary>
        /// <param name="isUpkeepType">Whether <paramref name="u"/>.UnitType is an upkeep unit type.</param>
        internal static SettleOutcome Settle(ref PendingUnit p, UnitSnapshot u, bool isUpkeepType)
        {
            if (!u.Valid || u.Dead || u.Owner != p.Owner)
                return SettleOutcome.Drop;
            if (p.GlobalId != 0 && u.GlobalId != p.GlobalId)
                return SettleOutcome.Drop; // the slot holds another unit now

            // A unit without a GlobalId yet cannot be registered: wait for the game to assign one.
            if (u.Alive && u.GlobalId != 0)
            {
                if (p.Kind == PendingKind.Spawn)
                    return isUpkeepType ? SettleOutcome.RegisterIfAbsent : SettleOutcome.Drop;
                if (u.UnitType != p.FromType)
                    return isUpkeepType ? SettleOutcome.Register : SettleOutcome.Unregister;
            }

            p.Age++;
            return p.Age > MaxSettleTicks ? SettleOutcome.Drop : SettleOutcome.Wait;
        }

        /// <summary>What the monthly pass does with one registration.</summary>
        /// <param name="isUpkeepType">Whether <paramref name="u"/>.UnitType is an upkeep unit type.</param>
        internal static BillAction Classify(Registration r, int globalId, UnitSnapshot u, int localPlayerId, bool isUpkeepType)
        {
            if (!u.Valid || u.Dead || u.GlobalId != globalId || u.Owner != localPlayerId)
                return BillAction.Remove;
            if (!u.Alive)
                return BillAction.Skip;
            if (u.UnitType != r.UnitType)
                return isUpkeepType ? BillAction.Rebase : BillAction.Remove;
            if (r.Month == 0)
                return BillAction.Rebase;
            return BillAction.Evaluate;
        }
    }
}
