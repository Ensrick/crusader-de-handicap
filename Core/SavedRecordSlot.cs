// Core/SavedRecordSlot.cs
//
// PURPOSE: Holds the army upkeep record read from a loaded save, and knows when it belongs to the
//   mission being built. SE reads mod save data while it loads the save (ModSaveDataAPI load
//   callback, invoked from SE's own OnLoadSave handler, Pre and Post phase alike), and only when the
//   save has a record; the mission state is built afterwards. This class keeps a record from leaking
//   into another mission:
//   - A record counts only for the save load that delivered it: BeginLoad and EndLoad drop a record
//     delivered during an earlier load (a save without a record delivers nothing). A load window
//     that closes without our Post handler ends that load too (since 1.3.9): its record stays for
//     the mission, and the next load accepts or drops records as after a normal load.
//   - The load window lasts from our OnLoadSave Pre handler until the load is over: the first game
//     tick after our OnLoadSave Post handler, an explicit EndWindow (SE OnPostLoad of the save, or a
//     map file being loaded), or MaxTicksWithoutEndLoad ticks if OnLoadSave Post never comes. Map
//     events inside the window are part of the load, not a new mission.
//   - Discard (a new mission, or the end of one outside a load) forgets the record.
//   - An unreadable or newer-format record is remembered as "foreign" for the whole mission: the
//     caller then leaves the save's record untouched instead of overwriting it.
//   - Only the first delivery of a load counts; the second phase's identical delivery changes
//     nothing (so a record applied in between stays applied).
//
// ORDERING (SE v2.14.1): SE subscribes its archive loader to OnLoadSave during its own
//   LibraryLoaded, before any plugin that depends on it (GameMapArchiveManagerAPI.cs:90-100, called
//   from Bootstrap/Plugin.cs:375), and R3 notifies in subscription order, so in each phase the
//   delivery normally comes before our handler. A delivery that arrives after our Post handler
//   while the window is open is still counted for the load that just ended. SE raises OnLoadSave
//   Post synchronously right after the native load returns (BulkMapLoaderDetours.cs:180-185), so
//   OnPostLoad (EndWindow) cannot come before it.
//
// PURE LOGIC, not thread-safe: the caller serialises access (ArmyUpkeepSystem's lock).
//
namespace CrusaderDEHandicap.Core
{
    internal sealed class SavedRecordSlot
    {
        /// <summary>Game ticks after which a load window without OnLoadSave Post is closed anyway.</summary>
        internal const int MaxTicksWithoutEndLoad = 60;

        private int _serial;          // increments at EndLoad or when an unfinished window closes
        private UpkeepRecord _record;
        private int _recordSerial;
        private bool _applied;
        private bool _foreign;
        private int _foreignSerial;
        private bool _window;
        private bool _loadEnded;
        private int _windowTicks;

        /// <summary>The loaded save's record for the current mission, or null.</summary>
        internal UpkeepRecord Record => _record;

        /// <summary>True once the record has been applied to the mission's registrations.</summary>
        internal bool Applied => _applied;

        /// <summary>The record, while it has not been applied yet; else null.</summary>
        internal UpkeepRecord Unapplied => _applied ? null : _record;

        /// <summary>The loaded save had a record this version cannot read: never overwrite it.</summary>
        internal bool KeepsForeignRecord => _foreign;

        /// <summary>A save load is in progress or just finished.</summary>
        internal bool InLoadWindow => _window;

        /// <summary>
        /// False when this load already delivered its record: SE delivers the same bytes in both
        /// OnLoadSave phases, so the caller decodes only the first delivery.
        /// </summary>
        internal bool AcceptsDelivery() => !DeliveredFor(CurrentStamp());

        /// <summary>Stores a readable record. Returns false (and changes nothing) for a repeated delivery of this load.</summary>
        internal bool Deliver(UpkeepRecord record)
        {
            int stamp = CurrentStamp();
            if (DeliveredFor(stamp)) return false;
            _record = record;
            _recordSerial = stamp;
            _applied = false;
            _foreign = false;
            return true;
        }

        /// <summary>Notes an unreadable or newer-format record. Returns false (and changes nothing) for a repeated delivery of this load.</summary>
        internal bool DeliverForeign()
        {
            int stamp = CurrentStamp();
            if (DeliveredFor(stamp)) return false;
            _record = null;
            _applied = false;
            _foreign = true;
            _foreignSerial = stamp;
            return true;
        }

        /// <summary>Our OnLoadSave Pre handler.</summary>
        internal void BeginLoad()
        {
            DropUndelivered();
            _window = true;
            _loadEnded = false;
            _windowTicks = 0;
        }

        /// <summary>Our OnLoadSave Post handler.</summary>
        internal void EndLoad()
        {
            DropUndelivered();
            _serial++;
            _loadEnded = true;
        }

        /// <summary>Each game tick. Returns true when it closed the load window.</summary>
        internal bool OnGameTick()
        {
            if (!_window) return false;
            if (_loadEnded || ++_windowTicks > MaxTicksWithoutEndLoad) return EndWindow();
            return false;
        }

        /// <summary>The load is over (SE OnPostLoad of the save, or a map file load). Returns true when the window was open.</summary>
        internal bool EndWindow()
        {
            if (!_window) return false;
            // EndLoad normally retires this delivery stamp. A terminal close without Post
            // must do so too, while retaining this mission's record until the next load.
            if (!_loadEnded) _serial++;
            _window = false;
            _loadEnded = false;
            return true;
        }

        /// <summary>The record has been applied to the mission's registrations.</summary>
        internal void MarkApplied()
        {
            if (_record != null) _applied = true;
        }

        /// <summary>A new mission starts, or a mission ends, outside a save load.</summary>
        internal void Discard()
        {
            _record = null;
            _applied = false;
            _foreign = false;
            _window = false;
            _loadEnded = false;
        }

        // After our Post handler the serial already counts the next load: a late delivery belongs to the one that ended.
        private int CurrentStamp() => _window && _loadEnded ? _serial - 1 : _serial;

        private bool DeliveredFor(int stamp) =>
            (_record != null && _recordSerial == stamp) || (_foreign && _foreignSerial == stamp);

        private void DropUndelivered()
        {
            if (_record != null && _recordSerial != _serial) { _record = null; _applied = false; }
            if (_foreign && _foreignSerial != _serial) _foreign = false;
        }
    }
}
