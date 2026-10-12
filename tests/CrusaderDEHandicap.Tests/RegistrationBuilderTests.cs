using System.Collections.Generic;
using CrusaderDEHandicap.Core;
using Xunit;

namespace CrusaderDEHandicap.Tests
{
    public class RegistrationBuilderTests
    {
        private const int Archer = 22, Spearman = 24, Peasant = 1;
        private const int Local = 1, Ai = 2;
        private const uint Now = 14120;

        private struct Slot
        {
            public int Id;
            public UnitSnapshot U;
            public bool Upkeep;
        }

        private static Slot S(int id, int type, int gid, int owner = Local, bool alive = true, bool dead = false) =>
            new Slot
            {
                Id = id,
                U = new UnitSnapshot { Valid = true, Alive = alive, Dead = dead, UnitType = type, GlobalId = gid, Owner = owner },
                Upkeep = type != Peasant,
            };

        private static RegistrationBuilder Build(Dictionary<int, Registration> live, UpkeepRecord record, uint now, params Slot[] slots)
        {
            var b = new RegistrationBuilder(new Dictionary<int, Registration>());
            b.Begin(live, record, Local, now);
            foreach (Slot s in slots) b.Add(s.Id, s.U, s.Upkeep);
            b.Commit();
            return b;
        }

        private static UpkeepRecord Record(params int[] gidMonthType)
        {
            var r = new UpkeepRecord { LastBilledAbsMonth = Now };
            for (int i = 0; i < gidMonthType.Length; i += 3)
                r.Entries[gidMonthType[i]] = new UpkeepRecordEntry { Month = (uint)gidMonthType[i + 1], UnitType = gidMonthType[i + 2] };
            return r;
        }

        [Fact]
        public void NewMission_RegistersLocalUpkeepUnitsAtTheCurrentMonth()
        {
            var live = new Dictionary<int, Registration>();
            RegistrationBuilder b = Build(live, null, Now,
                S(1, Archer, 101), S(2, Spearman, 102), S(3, Archer, 103, owner: Ai), S(4, Peasant, 104), S(5, Archer, 0));

            Assert.Equal(2, live.Count);
            Assert.Equal(Now, live[101].Month);
            Assert.Equal(1, live[101].UnitId);
            Assert.Equal(2, b.Fresh);
        }

        [Fact]
        public void SaveLoad_TakesTheSavedMonths()
        {
            var live = new Dictionary<int, Registration>();
            RegistrationBuilder b = Build(live, Record(101, 14100, Archer, 102, 14110, Archer), Now,
                S(1, Archer, 101), S(2, Spearman, 102), S(3, Archer, 103));

            Assert.Equal(14100u, live[101].Month); // saved
            Assert.Equal(Now, live[102].Month);    // saved as another type: new
            Assert.Equal(Now, live[103].Month);    // not in the save: new
            Assert.Equal(1, b.FromSave);
            Assert.Equal(2, b.Fresh);
        }

        [Fact]
        public void BuildingTwice_GivesTheSameRegistrations()
        {
            // OnLoadSave Post, then OnPostLoad (and possibly OnStartMap) build the same mission.
            UpkeepRecord rec = Record(101, 14100, Archer);
            Slot[] units = { S(1, Archer, 101), S(2, Archer, 102), S(3, Spearman, 103, alive: false) };
            var live = new Dictionary<int, Registration>();

            Build(live, rec, Now, units);
            var first = new Dictionary<int, Registration>(live);
            Build(live, rec, Now, units);

            Assert.Equal(first.Count, live.Count);
            foreach (KeyValuePair<int, Registration> kv in first)
            {
                Assert.Equal(kv.Value.Month, live[kv.Key].Month);
                Assert.Equal(kv.Value.UnitId, live[kv.Key].UnitId);
                Assert.Equal(kv.Value.UnitType, live[kv.Key].UnitType);
            }
        }

        [Fact]
        public void SecondBuildWithoutTheRecord_KeepsTheFirstBuildsMonths()
        {
            var live = new Dictionary<int, Registration>();
            Build(live, Record(101, 14100, Archer), Now, S(1, Archer, 101));
            RegistrationBuilder b = Build(live, null, Now, S(1, Archer, 101));
            Assert.Equal(14100u, live[101].Month);
            Assert.Equal(1, b.Kept);
        }

        [Fact]
        public void GoneUnits_AreDropped()
        {
            var live = new Dictionary<int, Registration>();
            Build(live, null, Now, S(1, Archer, 101), S(2, Archer, 102));
            Build(live, null, Now, S(1, Archer, 101), S(2, Archer, 102, alive: false, dead: true));
            Assert.True(live.ContainsKey(101));
            Assert.False(live.ContainsKey(102));
        }

        [Fact]
        public void TransientUnit_KeepsItsRegistration()
        {
            var live = new Dictionary<int, Registration>();
            Build(live, null, 14100, S(1, Archer, 101));
            RegistrationBuilder b = Build(live, Record(101, 14090, Archer), Now, S(1, Archer, 101, alive: false));
            Assert.Equal(14100u, live[101].Month); // kept as it was
            Assert.Equal(1, b.Kept);
        }

        [Fact]
        public void TransientUnitWithoutRegistration_IsLeftForTheMonthlyPass()
        {
            var live = new Dictionary<int, Registration>();
            RegistrationBuilder b = Build(live, Record(101, 14090, Archer), Now, S(1, Archer, 101, alive: false));
            Assert.Empty(live);
            Assert.Equal(0, b.Kept + b.Fresh + b.FromSave);
        }

        [Fact]
        public void ARegistrationOfAnotherSlot_IsNotKept()
        {
            // A restarted mission with the same GlobalId in another slot starts fresh.
            var live = new Dictionary<int, Registration> { [101] = new Registration { UnitId = 7, Month = 14000, UnitType = Archer } };
            Build(live, null, Now, S(1, Archer, 101));
            Assert.Equal(Now, live[101].Month);
            Assert.Equal(1, live[101].UnitId);
        }
    }
}
