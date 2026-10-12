using CrusaderDEHandicap.Core;
using Xunit;

namespace CrusaderDEHandicap.Tests
{
    public class UpkeepRulesTests
    {
        private const int Archer = 22, Spearman = 24, Peasant = 1;
        private const int Local = 1;

        private static UnitSnapshot Unit(int type, int gid, bool alive = true, bool dead = false, int owner = Local) =>
            new UnitSnapshot { Valid = true, Alive = alive, Dead = dead, UnitType = type, GlobalId = gid, Owner = owner };

        // --- IsDue: the 1.0 billing rule ---

        [Theory]
        [InlineData(0u, 0, 1, true)]   // grace 0: due from the first month pass
        [InlineData(1u, 2, 1, false)]  // inside grace
        [InlineData(2u, 2, 1, true)]   // grace just ended
        [InlineData(2u, 2, 3, true)]   // first bill after grace
        [InlineData(3u, 2, 3, false)]
        [InlineData(5u, 2, 3, true)]   // every 3 months after grace
        [InlineData(4u, 0, 0, true)]   // period 0 counts as 1
        [InlineData(4u, -2, 1, true)]  // negative grace counts as 0
        public void IsDue_FollowsGraceAndPeriod(uint monthsAlive, int grace, int period, bool expected)
        {
            Assert.Equal(expected, UpkeepRules.IsDue(monthsAlive, grace, period));
        }

        [Fact]
        public void MonthsAlive_IsZeroForAFutureRegistration()
        {
            Assert.Equal(0u, UpkeepRules.MonthsAlive(100, 105));
            Assert.Equal(3u, UpkeepRules.MonthsAlive(103, 100));
        }

        // --- ResolveMonth: building a mission's state ---

        [Fact]
        public void ResolveMonth_UsesTheSavedMonth_ForTheSameUnitAndType()
        {
            var rec = new UpkeepRecord();
            rec.Entries[50] = new UpkeepRecordEntry { Month = 14100, UnitType = Archer };
            MonthSource src;
            Assert.Equal(14100u, UpkeepRules.ResolveMonth(rec, false, default(Registration), 9, 50, Archer, 14120, out src));
            Assert.Equal(MonthSource.Save, src);
        }

        [Fact]
        public void ResolveMonth_IgnoresASavedEntryOfAnotherType()
        {
            var rec = new UpkeepRecord();
            rec.Entries[50] = new UpkeepRecordEntry { Month = 14100, UnitType = Spearman };
            MonthSource src;
            Assert.Equal(14120u, UpkeepRules.ResolveMonth(rec, false, default(Registration), 9, 50, Archer, 14120, out src));
            Assert.Equal(MonthSource.Current, src);
        }

        [Fact]
        public void ResolveMonth_NeverUsesAMonthLaterThanToday()
        {
            // A restarted mission goes back to its start date: a later month belongs to the earlier run.
            var rec = new UpkeepRecord();
            rec.Entries[50] = new UpkeepRecordEntry { Month = 14130, UnitType = Archer };
            var live = new Registration { UnitId = 9, Month = 14125, UnitType = Archer };
            MonthSource src;
            Assert.Equal(14120u, UpkeepRules.ResolveMonth(rec, true, live, 9, 50, Archer, 14120, out src));
            Assert.Equal(MonthSource.Current, src);
        }

        [Fact]
        public void ResolveMonth_KeepsAnEarlierBuildOfTheSameSlot()
        {
            var live = new Registration { UnitId = 9, Month = 14100, UnitType = Archer };
            MonthSource src;
            Assert.Equal(14100u, UpkeepRules.ResolveMonth(null, true, live, 9, 50, Archer, 14120, out src));
            Assert.Equal(MonthSource.Kept, src);
        }

        [Fact]
        public void ResolveMonth_DoesNotKeepARegistrationOfAnotherSlot()
        {
            var live = new Registration { UnitId = 8, Month = 14100, UnitType = Archer };
            MonthSource src;
            Assert.Equal(14120u, UpkeepRules.ResolveMonth(null, true, live, 9, 50, Archer, 14120, out src));
            Assert.Equal(MonthSource.Current, src);
        }

        [Fact]
        public void ResolveMonth_PrefersTheSaveOverAnEarlierBuild()
        {
            var rec = new UpkeepRecord();
            rec.Entries[50] = new UpkeepRecordEntry { Month = 14090, UnitType = Archer };
            var live = new Registration { UnitId = 9, Month = 14120, UnitType = Archer };
            MonthSource src;
            Assert.Equal(14090u, UpkeepRules.ResolveMonth(rec, true, live, 9, 50, Archer, 14120, out src));
            Assert.Equal(MonthSource.Save, src);
        }

        [Fact]
        public void ResolveLastBilled_OnlyWhenNotInTheFuture()
        {
            var rec = new UpkeepRecord { LastBilledAbsMonth = 14120 };
            Assert.Equal(14120u, UpkeepRules.ResolveLastBilled(rec, 14120));
            Assert.Equal(0u, UpkeepRules.ResolveLastBilled(rec, 14119));
            Assert.Equal(0u, UpkeepRules.ResolveLastBilled(null, 14119));
        }

        // --- Settle: pending recruits, disbands and spawns ---

        [Fact]
        public void Recruit_WaitsWhileTheSlotIsStillAPeasant_ThenRegisters()
        {
            var p = new PendingUnit { UnitId = 9, GlobalId = 50, Owner = Local, FromType = Peasant, Kind = PendingKind.Recruit };

            Assert.Equal(SettleOutcome.Wait, UpkeepRules.Settle(ref p, Unit(Peasant, 50), false));
            Assert.Equal(SettleOutcome.Wait, UpkeepRules.Settle(ref p, Unit(Peasant, 50, alive: false), false)); // transient state
            Assert.Equal(2, p.Age);
            Assert.Equal(SettleOutcome.Register, UpkeepRules.Settle(ref p, Unit(Archer, 50), true));
        }

        [Fact]
        public void Recruit_KilledOnTheWay_IsDropped()
        {
            var p = new PendingUnit { UnitId = 9, GlobalId = 50, Owner = Local, FromType = Peasant, Kind = PendingKind.Recruit };
            Assert.Equal(SettleOutcome.Drop, UpkeepRules.Settle(ref p, Unit(Peasant, 50, alive: false, dead: true), false));
        }

        [Fact]
        public void Recruit_InAReusedSlot_IsDropped()
        {
            var p = new PendingUnit { UnitId = 9, GlobalId = 50, Owner = Local, FromType = Peasant, Kind = PendingKind.Recruit };
            Assert.Equal(SettleOutcome.Drop, UpkeepRules.Settle(ref p, Unit(Archer, 51), true));
            Assert.Equal(SettleOutcome.Drop, UpkeepRules.Settle(ref p, new UnitSnapshot(), false)); // invalid slot
        }

        [Fact]
        public void Recruit_ThatNeverCompletes_TimesOut()
        {
            var p = new PendingUnit { UnitId = 9, GlobalId = 50, Owner = Local, FromType = Peasant, Kind = PendingKind.Recruit,
                                      Age = UpkeepRules.MaxSettleTicks };
            Assert.Equal(SettleOutcome.Drop, UpkeepRules.Settle(ref p, Unit(Peasant, 50), false));
        }

        [Fact]
        public void Recruit_IntoANonUpkeepType_Unregisters()
        {
            var p = new PendingUnit { UnitId = 9, GlobalId = 50, Owner = Local, FromType = Peasant, Kind = PendingKind.Recruit };
            Assert.Equal(SettleOutcome.Unregister, UpkeepRules.Settle(ref p, Unit(60, 50), false));
        }

        [Fact]
        public void Disband_Unregisters_OnceTheTypeChanged()
        {
            var p = new PendingUnit { UnitId = 9, GlobalId = 50, Owner = Local, FromType = Archer, Kind = PendingKind.Disband };
            Assert.Equal(SettleOutcome.Wait, UpkeepRules.Settle(ref p, Unit(Archer, 50), true));
            Assert.Equal(SettleOutcome.Unregister, UpkeepRules.Settle(ref p, Unit(Peasant, 50), false));
        }

        [Fact]
        public void Spawn_RegistersIfAbsent_OnceAlive()
        {
            var p = new PendingUnit { UnitId = 9, GlobalId = 50, Owner = Local, FromType = Archer, Kind = PendingKind.Spawn };
            Assert.Equal(SettleOutcome.Wait, UpkeepRules.Settle(ref p, Unit(Archer, 50, alive: false), true)); // NeedsInit
            Assert.Equal(SettleOutcome.RegisterIfAbsent, UpkeepRules.Settle(ref p, Unit(Archer, 50), true));
        }

        [Fact]
        public void OwnerChange_Drops()
        {
            var p = new PendingUnit { UnitId = 9, GlobalId = 50, Owner = Local, FromType = Peasant, Kind = PendingKind.Recruit };
            Assert.Equal(SettleOutcome.Drop, UpkeepRules.Settle(ref p, Unit(Archer, 50, owner: 2), true));
        }

        [Fact]
        public void Spawn_WithoutAGlobalIdYet_WaitsForOne()
        {
            var p = new PendingUnit { UnitId = 9, GlobalId = 0, Owner = Local, FromType = Archer, Kind = PendingKind.Spawn };
            Assert.Equal(SettleOutcome.Wait, UpkeepRules.Settle(ref p, Unit(Archer, 0), true));
            Assert.Equal(SettleOutcome.RegisterIfAbsent, UpkeepRules.Settle(ref p, Unit(Archer, 77), true));
        }

        [Fact]
        public void IsRegistrable_NeedsAnAliveLocalUpkeepUnitWithAGlobalId()
        {
            Assert.True(UpkeepRules.IsRegistrable(Unit(Archer, 50), Local, true));
            Assert.False(UpkeepRules.IsRegistrable(Unit(Archer, 0), Local, true));
            Assert.False(UpkeepRules.IsRegistrable(Unit(Archer, 50, alive: false), Local, true));
            Assert.False(UpkeepRules.IsRegistrable(Unit(Archer, 50, owner: 2), Local, true));
            Assert.False(UpkeepRules.IsRegistrable(Unit(Peasant, 50), Local, false));
            Assert.False(UpkeepRules.IsRegistrable(new UnitSnapshot(), Local, true));
        }

        [Fact]
        public void IsTransientLocal_IsNeitherAliveNorDead()
        {
            Assert.True(UpkeepRules.IsTransientLocal(Unit(Archer, 50, alive: false), Local));
            Assert.False(UpkeepRules.IsTransientLocal(Unit(Archer, 50), Local));
            Assert.False(UpkeepRules.IsTransientLocal(Unit(Archer, 50, alive: false, dead: true), Local));
            Assert.False(UpkeepRules.IsTransientLocal(Unit(Archer, 50, alive: false, owner: 2), Local));
            Assert.False(UpkeepRules.IsTransientLocal(Unit(Archer, 0, alive: false), Local));
        }

        // --- Classify: the monthly pass ---

        [Fact]
        public void Classify_EvaluatesTheSameUnit()
        {
            var r = new Registration { UnitId = 9, Month = 100, UnitType = Archer };
            Assert.Equal(BillAction.Evaluate, UpkeepRules.Classify(r, 50, Unit(Archer, 50), Local, true));
        }

        [Fact]
        public void Classify_RemovesAGoneOrReusedSlot()
        {
            var r = new Registration { UnitId = 9, Month = 100, UnitType = Archer };
            Assert.Equal(BillAction.Remove, UpkeepRules.Classify(r, 50, Unit(Archer, 51), Local, true));                 // reused slot
            Assert.Equal(BillAction.Remove, UpkeepRules.Classify(r, 50, Unit(Archer, 50, false, true), Local, true));    // dead
            Assert.Equal(BillAction.Remove, UpkeepRules.Classify(r, 50, new UnitSnapshot(), Local, false));              // invalid
            Assert.Equal(BillAction.Remove, UpkeepRules.Classify(r, 50, Unit(Archer, 50, owner: 3), Local, true));       // other owner
            Assert.Equal(BillAction.Remove, UpkeepRules.Classify(r, 50, Unit(Peasant, 50), Local, false));               // disbanded
        }

        [Fact]
        public void Classify_SkipsATransientState()
        {
            var r = new Registration { UnitId = 9, Month = 100, UnitType = Archer };
            Assert.Equal(BillAction.Skip, UpkeepRules.Classify(r, 50, Unit(Archer, 50, alive: false), Local, true));
        }

        [Fact]
        public void Classify_RebasesATypeChangeOrUnknownMonth()
        {
            var r = new Registration { UnitId = 9, Month = 100, UnitType = Archer };
            Assert.Equal(BillAction.Rebase, UpkeepRules.Classify(r, 50, Unit(Spearman, 50), Local, true));
            var unknown = new Registration { UnitId = 9, Month = 0, UnitType = Archer };
            Assert.Equal(BillAction.Rebase, UpkeepRules.Classify(unknown, 50, Unit(Archer, 50), Local, true));
        }

        // --- Month clock (FWP-F-07) ---

        private const uint April = 1200 * 12 + 4, May = April + 1, June = April + 2, July = April + 3;

        [Fact]
        public void AdvanceMonth_FirstDateOfAMission_IsTheBaseline_NotBilled()
        {
            uint last = 0;
            Assert.False(UpkeepRules.AdvanceMonth(ref last, April));
            Assert.Equal(April, last);
        }

        [Fact]
        public void AdvanceMonth_NoDate_ChangesNothing()
        {
            uint last = 0;
            Assert.False(UpkeepRules.AdvanceMonth(ref last, 0));
            Assert.Equal(0u, last);
            last = May;
            Assert.False(UpkeepRules.AdvanceMonth(ref last, 0));
            Assert.Equal(May, last);
        }

        [Fact]
        public void AdvanceMonth_EachNewMonthBilledOnce()
        {
            uint last = April;
            Assert.False(UpkeepRules.AdvanceMonth(ref last, April));
            Assert.True(UpkeepRules.AdvanceMonth(ref last, May));
            Assert.False(UpkeepRules.AdvanceMonth(ref last, May));
            Assert.True(UpkeepRules.AdvanceMonth(ref last, June));
            Assert.Equal(June, last);
        }

        [Fact]
        public void AdvanceMonth_DayOneOfANewMap_NoChargeWhateverThePreviousMapWasAt()
        {
            // The F-07 scenario: the previous map ended in July, the new one starts in April. SE's
            // month reactive reports 7 -> 4 at the first date update; the mission's first game tick
            // (just before that update) already took April as the baseline.
            uint last = 0;                                       // OnStartMap Pre cleared the clock
            Assert.False(UpkeepRules.AdvanceMonth(ref last, April)); // first game tick
            Assert.False(UpkeepRules.AdvanceMonth(ref last, April)); // reactive 7 -> 4: same month, no bill
            Assert.True(UpkeepRules.AdvanceMonth(ref last, May));    // one month later: billed

            // Paused start: the reactive change comes before any game tick.
            last = 0;
            Assert.False(UpkeepRules.AdvanceMonth(ref last, April)); // reactive 0 -> 4 (first map after launch)
            Assert.False(UpkeepRules.AdvanceMonth(ref last, April)); // first game tick
            Assert.True(UpkeepRules.AdvanceMonth(ref last, May));
        }

        [Fact]
        public void AdvanceMonth_SaveSeed_ContinuesBilling()
        {
            uint last = May; // EndSaveLoad: the save's last billed month
            Assert.False(UpkeepRules.AdvanceMonth(ref last, May));
            Assert.True(UpkeepRules.AdvanceMonth(ref last, June));
            last = May;      // saved after the month changed but before it was billed
            Assert.True(UpkeepRules.AdvanceMonth(ref last, June));
        }

        [Fact]
        public void AdvanceMonth_DateSetBack_IsBilled_AsBefore()
        {
            uint last = July;
            Assert.True(UpkeepRules.AdvanceMonth(ref last, May));
            Assert.Equal(May, last);
        }
    }
}
