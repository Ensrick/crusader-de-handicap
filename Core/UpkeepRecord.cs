// Core/UpkeepRecord.cs
//
// PURPOSE: The army upkeep record a save carries (SE ModSaveDataAPI, see
//   Systems/ArmyUpkeepSystem.cs): for each registered unit, keyed by the game's per-unit GlobalId,
//   the absolute month it was registered and its unit type, plus the last month that was billed.
//   This file holds the record and its versioned binary format.
//
// PURE LOGIC: no game, BepInEx or Script Extender types; unit tested in tests/CrusaderDEHandicap.Tests.
//
// FORMAT (little-endian; version 1):
//   offset  size  field
//   0       4     magic "HDUP"
//   4       2     formatVersion       version of the writer (1)
//   6       2     minReaderVersion    oldest reader that can read this record (1)
//   8       2     headerSize          bytes before the first entry (20 in version 1)
//   10      2     entrySize           bytes per entry (12 in version 1)
//   12      4     lastBilledAbsMonth  0 = none
//   16      4     entryCount
//   then entryCount entries of entrySize bytes; version 1 reads the first 12 of each:
//   +0 int GlobalId, +4 uint registered absolute month, +8 int unit type (eChimps).
//
// COMPATIBILITY RULES:
//   - A later writer that only adds fields keeps minReaderVersion 1 and grows headerSize and/or
//     entrySize; this reader then reads the fields it knows and ignores the rest.
//   - A record whose minReaderVersion is above ReaderVersion is NewerFormat; a record with a wrong
//     magic or a damaged header is Unreadable. Neither is applied, and the caller keeps such a
//     record unchanged in the save (it never overwrites it), so nothing is wiped.
//   - Entries are checked one by one: a bad entry (GlobalId 0, month 0, type <= 0) or a duplicate
//     GlobalId is skipped without dropping the others; a record cut short keeps every complete entry.
//
using System.Collections.Generic;

namespace CrusaderDEHandicap.Core
{
    internal struct UpkeepRecordEntry
    {
        internal uint Month;    // absolute month (year * 12 + month) the unit was registered
        internal int UnitType;  // eChimps value
    }

    internal sealed class UpkeepRecord
    {
        internal uint LastBilledAbsMonth;
        internal readonly Dictionary<int, UpkeepRecordEntry> Entries = new Dictionary<int, UpkeepRecordEntry>();
    }

    internal enum UpkeepRecordStatus
    {
        Ok,
        Unreadable,
        NewerFormat,
    }

    internal struct UpkeepRecordReadResult
    {
        internal UpkeepRecordStatus Status;
        internal int FormatVersion;  // 0 when the header could not be read
        internal int Read;           // entries added to the record
        internal int Skipped;        // entries with an invalid field
        internal int Duplicates;     // entries whose GlobalId was already read (the first one is kept)
        internal bool Truncated;     // fewer complete entries than entryCount
    }

    internal static class UpkeepRecordCodec
    {
        internal const ushort FormatVersion = 1;
        /// <summary>Highest minReaderVersion this code can read.</summary>
        internal const ushort ReaderVersion = 1;

        internal const int HeaderSizeV1 = 20;
        internal const int EntrySizeV1  = 12;

        private const byte M0 = (byte)'H', M1 = (byte)'D', M2 = (byte)'U', M3 = (byte)'P';

        /// <summary>
        /// Encodes a version-1 record. Sorts <paramref name="entries"/> in place by GlobalId so the
        /// same state always gives the same bytes. Never returns an empty array (SE skips those).
        /// </summary>
        internal static byte[] Encode(uint lastBilledAbsMonth, List<KeyValuePair<int, UpkeepRecordEntry>> entries)
        {
            int count = entries == null ? 0 : entries.Count;
            if (count > 1) entries.Sort((a, b) => a.Key.CompareTo(b.Key));

            var data = new byte[HeaderSizeV1 + count * EntrySizeV1];
            data[0] = M0; data[1] = M1; data[2] = M2; data[3] = M3;
            WriteU16(data, 4, FormatVersion);
            WriteU16(data, 6, 1);
            WriteU16(data, 8, HeaderSizeV1);
            WriteU16(data, 10, EntrySizeV1);
            WriteU32(data, 12, lastBilledAbsMonth);
            WriteU32(data, 16, (uint)count);

            int o = HeaderSizeV1;
            for (int i = 0; i < count; i++, o += EntrySizeV1)
            {
                KeyValuePair<int, UpkeepRecordEntry> e = entries[i];
                WriteU32(data, o, (uint)e.Key);
                WriteU32(data, o + 4, e.Value.Month);
                WriteU32(data, o + 8, (uint)e.Value.UnitType);
            }
            return data;
        }

        /// <summary>
        /// Reads a record into <paramref name="into"/> (which the caller passes empty). On Unreadable or
        /// NewerFormat nothing is added.
        /// </summary>
        internal static UpkeepRecordReadResult TryDecode(byte[] data, UpkeepRecord into)
        {
            var r = new UpkeepRecordReadResult { Status = UpkeepRecordStatus.Unreadable };
            if (data == null || data.Length < 12) return r;
            if (data[0] != M0 || data[1] != M1 || data[2] != M2 || data[3] != M3) return r;

            r.FormatVersion = ReadU16(data, 4);
            int minReader   = ReadU16(data, 6);
            int headerSize  = ReadU16(data, 8);
            int entrySize   = ReadU16(data, 10);

            if (minReader > ReaderVersion)
            {
                r.Status = UpkeepRecordStatus.NewerFormat;
                return r;
            }
            if (data.Length < HeaderSizeV1 || headerSize < HeaderSizeV1 || headerSize > data.Length || entrySize < EntrySizeV1)
                return r;

            int count = (int)ReadU32(data, 16);
            if (count < 0) return r;

            int available = (data.Length - headerSize) / entrySize;
            int n = count < available ? count : available;
            r.Truncated = count > available;

            into.LastBilledAbsMonth = ReadU32(data, 12);
            int o = headerSize;
            for (int i = 0; i < n; i++, o += entrySize)
            {
                int  globalId = (int)ReadU32(data, o);
                uint month    = ReadU32(data, o + 4);
                int  unitType = (int)ReadU32(data, o + 8);
                if (globalId == 0 || month == 0 || unitType <= 0) { r.Skipped++; continue; }
                if (into.Entries.ContainsKey(globalId)) { r.Duplicates++; continue; }
                into.Entries.Add(globalId, new UpkeepRecordEntry { Month = month, UnitType = unitType });
                r.Read++;
            }

            r.Status = UpkeepRecordStatus.Ok;
            return r;
        }

        private static void WriteU16(byte[] d, int o, int v)
        {
            d[o]     = (byte)v;
            d[o + 1] = (byte)(v >> 8);
        }

        private static void WriteU32(byte[] d, int o, uint v)
        {
            d[o]     = (byte)v;
            d[o + 1] = (byte)(v >> 8);
            d[o + 2] = (byte)(v >> 16);
            d[o + 3] = (byte)(v >> 24);
        }

        private static int ReadU16(byte[] d, int o) => d[o] | (d[o + 1] << 8);

        private static uint ReadU32(byte[] d, int o) =>
            (uint)(d[o] | (d[o + 1] << 8) | (d[o + 2] << 16) | (d[o + 3] << 24));
    }
}
