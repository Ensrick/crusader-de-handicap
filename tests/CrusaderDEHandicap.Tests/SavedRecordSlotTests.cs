using CrusaderDEHandicap.Core;
using Xunit;

namespace CrusaderDEHandicap.Tests
{
    public class SavedRecordSlotTests
    {
        // SE delivers the record from its own OnLoadSave handler in both phases, before ours.

        [Fact]
        public void SaveLoad_DeliveredTwice_IsOneRecord_AndStaysForTheMission()
        {
            var slot = new SavedRecordSlot();
            var rec = new UpkeepRecord();

            Assert.True(slot.Deliver(rec));   // Pre delivery: first of this load
            slot.BeginLoad();
            Assert.True(slot.InLoadWindow);
            Assert.False(slot.Deliver(rec));  // Post delivery: same load
            slot.EndLoad();

            Assert.Same(rec, slot.Record);
            Assert.True(slot.InLoadWindow);   // until the first game tick
            Assert.True(slot.OnGameTick());
            Assert.False(slot.InLoadWindow);
            Assert.False(slot.OnGameTick());
            Assert.Same(rec, slot.Record);    // kept for the mission (save merge, later builds)
        }

        [Fact]
        public void GameTick_DuringTheLoad_DoesNotCloseTheWindow()
        {
            var slot = new SavedRecordSlot();
            slot.BeginLoad();
            Assert.False(slot.OnGameTick());  // before our OnLoadSave Post handler
            Assert.True(slot.InLoadWindow);
            slot.EndLoad();
            Assert.True(slot.OnGameTick());
        }

        [Fact]
        public void ASaveWithoutARecord_DropsTheRecordOfAnEarlierLoad()
        {
            var slot = new SavedRecordSlot();
            slot.Deliver(new UpkeepRecord());
            slot.BeginLoad();
            slot.EndLoad();
            slot.OnGameTick();

            // Load another save that carries no record: SE delivers nothing.
            slot.BeginLoad();
            Assert.Null(slot.Record);
            slot.EndLoad();
            Assert.Null(slot.Record);
        }

        [Fact]
        public void ANewRecord_ReplacesTheOldOne()
        {
            var slot = new SavedRecordSlot();
            var a = new UpkeepRecord();
            var b = new UpkeepRecord();
            slot.Deliver(a); slot.BeginLoad(); slot.EndLoad(); slot.OnGameTick();

            Assert.True(slot.Deliver(b));     // next load, first delivery again
            slot.BeginLoad();
            Assert.Same(b, slot.Record);
            slot.EndLoad();
            Assert.Same(b, slot.Record);
        }

        [Fact]
        public void ForeignRecord_IsKeptForTheMission_AndClearedByTheNextLoad()
        {
            var slot = new SavedRecordSlot();
            Assert.True(slot.DeliverForeign());
            slot.BeginLoad();
            Assert.False(slot.DeliverForeign());
            slot.EndLoad();
            slot.OnGameTick();
            Assert.True(slot.KeepsForeignRecord);
            Assert.Null(slot.Record);

            slot.Deliver(new UpkeepRecord());
            slot.BeginLoad();
            Assert.False(slot.KeepsForeignRecord);
        }

        [Fact]
        public void ForeignRecord_IsClearedByALoadWithoutRecord()
        {
            var slot = new SavedRecordSlot();
            slot.DeliverForeign(); slot.BeginLoad(); slot.EndLoad(); slot.OnGameTick();
            slot.BeginLoad();
            Assert.False(slot.KeepsForeignRecord);
        }

        [Fact]
        public void Discard_ForgetsEverything()
        {
            var slot = new SavedRecordSlot();
            slot.Deliver(new UpkeepRecord());
            slot.BeginLoad();
            slot.MarkApplied();
            slot.Discard();
            Assert.Null(slot.Record);
            Assert.False(slot.Applied);
            Assert.False(slot.InLoadWindow);
            Assert.False(slot.KeepsForeignRecord);
        }

        [Fact]
        public void DeliveryAfterOurPostHandler_StillBelongsToThatLoad()
        {
            // If SE's Post-phase delivery ever ran after our handler, the result must not change.
            var slot = new SavedRecordSlot();
            var rec = new UpkeepRecord();
            slot.Deliver(rec);
            slot.BeginLoad();
            slot.EndLoad();
            Assert.False(slot.Deliver(rec));  // same load: no second log line
            slot.OnGameTick();

            slot.BeginLoad();                 // next load, a save without a record
            Assert.Null(slot.Record);
        }

        [Fact]
        public void DeliveryBeforeOurPreHandlerOrAfterIt_IsKept()
        {
            var slot = new SavedRecordSlot();
            slot.BeginLoad();                 // our Pre handler first
            var rec = new UpkeepRecord();
            Assert.True(slot.Deliver(rec));
            slot.EndLoad();
            Assert.Same(rec, slot.Record);
        }

        [Fact]
        public void EndWindow_ClosesTheLoad_AndKeepsTheRecord()
        {
            var slot = new SavedRecordSlot();
            var rec = new UpkeepRecord();
            slot.Deliver(rec); slot.BeginLoad(); slot.EndLoad();
            Assert.True(slot.EndWindow());    // SE OnPostLoad of the save
            Assert.False(slot.InLoadWindow);
            Assert.False(slot.EndWindow());
            Assert.Same(rec, slot.Record);
        }

        [Fact]
        public void WindowWithoutPost_ClosesAfterTheTickLimit()
        {
            var slot = new SavedRecordSlot();
            slot.BeginLoad();
            for (int i = 0; i < SavedRecordSlot.MaxTicksWithoutEndLoad; i++)
                Assert.False(slot.OnGameTick());
            Assert.True(slot.OnGameTick());
            Assert.False(slot.InLoadWindow);
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public void UnfinishedWindow_NextLoadAcceptsItsOwnRecord(bool foreign, bool timeout)
        {
            var slot = new SavedRecordSlot();
            var previous = new UpkeepRecord();
            if (foreign) Assert.True(slot.DeliverForeign());
            else Assert.True(slot.Deliver(previous));
            slot.BeginLoad();
            if (!foreign) slot.MarkApplied();

            if (timeout)
            {
                for (int i = 0; i < SavedRecordSlot.MaxTicksWithoutEndLoad; i++)
                    Assert.False(slot.OnGameTick());
                Assert.True(slot.OnGameTick());
            }
            else Assert.True(slot.EndWindow());
            Assert.False(slot.EndWindow());
            Assert.False(slot.OnGameTick());
            Assert.False(slot.InLoadWindow);
            // Closing without Post retains this mission's saved data.
            Assert.Equal(foreign, slot.KeepsForeignRecord);
            if (!foreign) { Assert.Same(previous, slot.Record); Assert.True(slot.Applied); }

            var next = new UpkeepRecord();
            Assert.True(slot.AcceptsDelivery()); // the real callback checks this before decoding
            Assert.True(slot.Deliver(next));
            slot.BeginLoad();
            Assert.Same(next, slot.Unapplied);
            Assert.False(slot.KeepsForeignRecord);
            Assert.False(slot.DeliverForeign()); // normal duplicate delivery remains ignored
            slot.EndLoad();
            Assert.True(slot.OnGameTick());
            Assert.Same(next, slot.Record);
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public void UnfinishedWindow_NextLoadWithoutRecordDropsPriorData(bool foreign, bool timeout)
        {
            var slot = new SavedRecordSlot();
            if (foreign) slot.DeliverForeign();
            else slot.Deliver(new UpkeepRecord());
            slot.BeginLoad();
            if (timeout)
            {
                for (int i = 0; i < SavedRecordSlot.MaxTicksWithoutEndLoad; i++)
                    Assert.False(slot.OnGameTick());
                Assert.True(slot.OnGameTick());
            }
            else Assert.True(slot.EndWindow());
            Assert.False(slot.EndWindow());
            Assert.False(slot.OnGameTick());

            // A save with no record never invokes the delivery callback.
            slot.BeginLoad();
            Assert.Null(slot.Record);
            Assert.Null(slot.Unapplied);
            Assert.False(slot.Applied);
            Assert.False(slot.KeepsForeignRecord);
            slot.EndLoad();
            Assert.True(slot.OnGameTick());
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void PostAfterTheTimeout_KeepsTheSavesRecord_AndTheNextLoadStillStartsClean(bool foreign)
        {
            // If OnLoadSave Post ever came after the tick limit had closed the window, SE's Post-phase
            // delivery (same bytes, before our handler) must leave this save's record in place.
            var slot = new SavedRecordSlot();
            if (foreign) Assert.True(slot.DeliverForeign());
            else Assert.True(slot.Deliver(new UpkeepRecord()));
            slot.BeginLoad();
            for (int i = 0; i < SavedRecordSlot.MaxTicksWithoutEndLoad; i++)
                Assert.False(slot.OnGameTick());
            Assert.True(slot.OnGameTick());

            var again = new UpkeepRecord();
            Assert.True(slot.AcceptsDelivery());
            if (foreign) Assert.True(slot.DeliverForeign());
            else Assert.True(slot.Deliver(again));
            slot.EndLoad();
            Assert.False(slot.InLoadWindow);
            Assert.Equal(foreign, slot.KeepsForeignRecord);
            if (foreign) Assert.Null(slot.Record);
            else { Assert.Same(again, slot.Record); Assert.Same(again, slot.Unapplied); }

            slot.BeginLoad();                    // next load, a save without a record
            Assert.Null(slot.Record);
            Assert.False(slot.KeepsForeignRecord);
            slot.EndLoad();
            Assert.True(slot.OnGameTick());
        }

        [Fact]
        public void Unapplied_IsTheRecordUntilApplied()
        {
            var slot = new SavedRecordSlot();
            var rec = new UpkeepRecord();
            slot.Deliver(rec);
            Assert.Same(rec, slot.Unapplied);
            slot.MarkApplied();
            Assert.Null(slot.Unapplied);
            Assert.Same(rec, slot.Record);
        }

        [Fact]
        public void SecondPhaseDelivery_ChangesNothing_AndKeepsTheRecordApplied()
        {
            var slot = new SavedRecordSlot();
            var a = new UpkeepRecord();
            Assert.True(slot.AcceptsDelivery());
            slot.Deliver(a);
            slot.BeginLoad();
            slot.MarkApplied();                   // a mission build inside the load
            Assert.False(slot.AcceptsDelivery());
            Assert.False(slot.Deliver(new UpkeepRecord()));
            Assert.False(slot.DeliverForeign());
            slot.EndLoad();
            Assert.Same(a, slot.Record);
            Assert.True(slot.Applied);
            Assert.False(slot.KeepsForeignRecord);
        }

        [Fact]
        public void MarkApplied_NeedsARecord_AndResetsOnTheNextDelivery()
        {
            var slot = new SavedRecordSlot();
            slot.MarkApplied();
            Assert.False(slot.Applied);
            slot.Deliver(new UpkeepRecord());
            slot.MarkApplied();
            Assert.True(slot.Applied);
            slot.BeginLoad(); slot.EndLoad(); slot.OnGameTick();
            slot.Deliver(new UpkeepRecord());
            Assert.False(slot.Applied);
        }
    }
}
