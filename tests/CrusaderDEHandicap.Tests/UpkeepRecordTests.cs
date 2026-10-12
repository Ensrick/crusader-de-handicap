using System.Collections.Generic;
using CrusaderDEHandicap.Core;
using Xunit;

namespace CrusaderDEHandicap.Tests
{
    public class UpkeepRecordTests
    {
        private static List<KeyValuePair<int, UpkeepRecordEntry>> Entries(params int[] gidMonthType)
        {
            var list = new List<KeyValuePair<int, UpkeepRecordEntry>>();
            for (int i = 0; i < gidMonthType.Length; i += 3)
                list.Add(new KeyValuePair<int, UpkeepRecordEntry>(gidMonthType[i],
                    new UpkeepRecordEntry { Month = (uint)gidMonthType[i + 1], UnitType = gidMonthType[i + 2] }));
            return list;
        }

        private static void PutU32(byte[] d, int o, uint v)
        {
            d[o] = (byte)v; d[o + 1] = (byte)(v >> 8); d[o + 2] = (byte)(v >> 16); d[o + 3] = (byte)(v >> 24);
        }

        private static void PutU16(byte[] d, int o, int v)
        {
            d[o] = (byte)v; d[o + 1] = (byte)(v >> 8);
        }

        [Fact]
        public void RoundTrip_KeepsEveryEntryAndTheLastBilledMonth()
        {
            byte[] bytes = UpkeepRecordCodec.Encode(14140, Entries(7, 14139, 22, 3, 14130, 24, 900, 14140, 22));
            var rec = new UpkeepRecord();
            UpkeepRecordReadResult r = UpkeepRecordCodec.TryDecode(bytes, rec);

            Assert.Equal(UpkeepRecordStatus.Ok, r.Status);
            Assert.Equal(1, r.FormatVersion);
            Assert.Equal(3, r.Read);
            Assert.Equal(0, r.Skipped);
            Assert.False(r.Truncated);
            Assert.Equal(14140u, rec.LastBilledAbsMonth);
            Assert.Equal(14130u, rec.Entries[3].Month);
            Assert.Equal(24, rec.Entries[3].UnitType);
            Assert.Equal(14139u, rec.Entries[7].Month);
            Assert.Equal(14140u, rec.Entries[900].Month);
        }

        [Fact]
        public void Encode_IsDeterministic_RegardlessOfInputOrder()
        {
            byte[] a = UpkeepRecordCodec.Encode(5, Entries(9, 100, 22, 1, 101, 23));
            byte[] b = UpkeepRecordCodec.Encode(5, Entries(1, 101, 23, 9, 100, 22));
            Assert.Equal(a, b);
        }

        [Fact]
        public void EmptyRecord_IsNotEmptyBytes_AndReadsBack()
        {
            // SE skips a zero-length payload, which would leave a stale record in the save.
            byte[] bytes = UpkeepRecordCodec.Encode(0, new List<KeyValuePair<int, UpkeepRecordEntry>>());
            Assert.Equal(UpkeepRecordCodec.HeaderSizeV1, bytes.Length);
            var rec = new UpkeepRecord();
            Assert.Equal(UpkeepRecordStatus.Ok, UpkeepRecordCodec.TryDecode(bytes, rec).Status);
            Assert.Empty(rec.Entries);
        }

        [Fact]
        public void WrongMagic_IsUnreadable_AndAddsNothing()
        {
            byte[] bytes = UpkeepRecordCodec.Encode(5, Entries(1, 100, 22));
            bytes[0] = (byte)'X';
            var rec = new UpkeepRecord();
            Assert.Equal(UpkeepRecordStatus.Unreadable, UpkeepRecordCodec.TryDecode(bytes, rec).Status);
            Assert.Empty(rec.Entries);
            Assert.Equal(0u, rec.LastBilledAbsMonth);
        }

        [Fact]
        public void NullOrShortData_IsUnreadable()
        {
            Assert.Equal(UpkeepRecordStatus.Unreadable, UpkeepRecordCodec.TryDecode(null, new UpkeepRecord()).Status);
            Assert.Equal(UpkeepRecordStatus.Unreadable, UpkeepRecordCodec.TryDecode(new byte[] { (byte)'H', (byte)'D' }, new UpkeepRecord()).Status);
            byte[] cut = UpkeepRecordCodec.Encode(5, Entries(1, 100, 22));
            System.Array.Resize(ref cut, 16); // header cut short
            Assert.Equal(UpkeepRecordStatus.Unreadable, UpkeepRecordCodec.TryDecode(cut, new UpkeepRecord()).Status);
        }

        [Fact]
        public void NewerIncompatibleFormat_IsReportedAsNewer_AndAddsNothing()
        {
            byte[] bytes = UpkeepRecordCodec.Encode(5, Entries(1, 100, 22));
            PutU16(bytes, 4, 3); // formatVersion 3
            PutU16(bytes, 6, 2); // needs reader 2
            var rec = new UpkeepRecord();
            UpkeepRecordReadResult r = UpkeepRecordCodec.TryDecode(bytes, rec);
            Assert.Equal(UpkeepRecordStatus.NewerFormat, r.Status);
            Assert.Equal(3, r.FormatVersion);
            Assert.Empty(rec.Entries);
        }

        [Fact]
        public void NewerAdditiveFormat_ReadsTheKnownFields()
        {
            // A later writer with a 24-byte header and 16-byte entries that still allows reader 1.
            var d = new byte[24 + 2 * 16];
            d[0] = (byte)'H'; d[1] = (byte)'D'; d[2] = (byte)'U'; d[3] = (byte)'P';
            PutU16(d, 4, 2); PutU16(d, 6, 1); PutU16(d, 8, 24); PutU16(d, 10, 16);
            PutU32(d, 12, 14000); PutU32(d, 16, 2); PutU32(d, 20, 0xDEADBEEF);
            PutU32(d, 24, 11); PutU32(d, 28, 13990); PutU32(d, 32, 22); PutU32(d, 36, 0xFFFFFFFF);
            PutU32(d, 40, 12); PutU32(d, 44, 13995); PutU32(d, 48, 23); PutU32(d, 52, 0xFFFFFFFF);

            var rec = new UpkeepRecord();
            UpkeepRecordReadResult r = UpkeepRecordCodec.TryDecode(d, rec);
            Assert.Equal(UpkeepRecordStatus.Ok, r.Status);
            Assert.Equal(2, r.Read);
            Assert.Equal(14000u, rec.LastBilledAbsMonth);
            Assert.Equal(13995u, rec.Entries[12].Month);
            Assert.Equal(23, rec.Entries[12].UnitType);
        }

        [Fact]
        public void OneBadEntry_IsSkipped_AndTheOthersAreKept()
        {
            byte[] bytes = UpkeepRecordCodec.Encode(5, Entries(1, 100, 22, 2, 0, 22, 3, 102, 0, 4, 103, 23));
            var rec = new UpkeepRecord();
            UpkeepRecordReadResult r = UpkeepRecordCodec.TryDecode(bytes, rec);
            Assert.Equal(UpkeepRecordStatus.Ok, r.Status);
            Assert.Equal(2, r.Read);    // gid 1 and gid 4
            Assert.Equal(2, r.Skipped); // month 0, type 0
            Assert.True(rec.Entries.ContainsKey(1));
            Assert.True(rec.Entries.ContainsKey(4));
        }

        [Fact]
        public void GlobalIdZero_IsSkipped()
        {
            byte[] bytes = UpkeepRecordCodec.Encode(5, Entries(0, 100, 22, 5, 100, 22));
            var rec = new UpkeepRecord();
            UpkeepRecordReadResult r = UpkeepRecordCodec.TryDecode(bytes, rec);
            Assert.Equal(1, r.Read);
            Assert.Equal(1, r.Skipped);
        }

        [Fact]
        public void DuplicateGlobalId_KeepsTheFirst()
        {
            byte[] bytes = UpkeepRecordCodec.Encode(5, Entries(7, 100, 22, 8, 100, 22));
            PutU32(bytes, UpkeepRecordCodec.HeaderSizeV1 + 12, 7); // second entry -> gid 7 too
            PutU32(bytes, UpkeepRecordCodec.HeaderSizeV1 + 16, 120);
            var rec = new UpkeepRecord();
            UpkeepRecordReadResult r = UpkeepRecordCodec.TryDecode(bytes, rec);
            Assert.Equal(1, r.Read);
            Assert.Equal(1, r.Duplicates);
            Assert.Equal(100u, rec.Entries[7].Month);
        }

        [Fact]
        public void RecordCutShort_KeepsEveryCompleteEntry()
        {
            byte[] bytes = UpkeepRecordCodec.Encode(5, Entries(1, 100, 22, 2, 101, 22, 3, 102, 22));
            System.Array.Resize(ref bytes, bytes.Length - 5); // last entry incomplete
            var rec = new UpkeepRecord();
            UpkeepRecordReadResult r = UpkeepRecordCodec.TryDecode(bytes, rec);
            Assert.Equal(UpkeepRecordStatus.Ok, r.Status);
            Assert.True(r.Truncated);
            Assert.Equal(2, r.Read);
            Assert.False(rec.Entries.ContainsKey(3));
        }

        [Fact]
        public void NegativeCount_IsUnreadable()
        {
            byte[] bytes = UpkeepRecordCodec.Encode(5, Entries(1, 100, 22));
            PutU32(bytes, 16, 0x80000000);
            Assert.Equal(UpkeepRecordStatus.Unreadable, UpkeepRecordCodec.TryDecode(bytes, new UpkeepRecord()).Status);
        }
    }
}
