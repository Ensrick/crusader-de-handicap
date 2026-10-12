using System.Collections.Generic;
using System.Linq;
using CrusaderDEHandicap.Core;
using Tomlyn.Model;
using Xunit;

namespace CrusaderDEHandicap.Tests
{
    public class TomlEntriesTests
    {
        // Shaped like the generated CrusaderDEHandicap_Upkeep.toml.
        private const string Upkeep =
            "# CrusaderDEHandicap - Army Upkeep\n" +   // line 1
            "#\n" +                                     // 2
            "\n" +                                      // 3
            "## Crusader (Barracks)\n" +                // 4
            "[CHIMP_TYPE_ARCHER]\n" +                   // 5
            "# Recruit cost: 12 gold\n" +               // 6
            "UpkeepPerMonth     = 3\n" +                // 7
            "MonthsBeforeUpkeep = 1\n" +                // 8
            "UpkeepPeriodMonths = 2\n" +                // 9
            "\n" +                                      // 10
            "[CHIMP_TYPE_SPEARMAN]\n" +                 // 11
            "UpkeepPerMonth     = 5x\n" +               // 12  syntax error
            "MonthsBeforeUpkeep = 0\n" +                // 13
            "\n" +                                      // 14
            "[CHIMP_TYPE_PIKEMAN]\n" +                  // 15
            "UpkeepPerMonth     = 4\n";                 // 16

        private static TomlTable Values(TomlEntry e, string name) => (TomlTable)e.Model[name];

        [Fact]
        public void OneSyntaxError_OnlyThatEntryIsLost()
        {
            List<TomlEntry> entries = TomlEntries.Read(Upkeep);

            Assert.Equal(4, entries.Count); // root part + three entries
            Assert.Null(entries[0].Name);
            Assert.NotNull(entries[0].Model);
            Assert.Empty(entries[0].Model);

            TomlEntry archer = entries[1];
            Assert.Equal("CHIMP_TYPE_ARCHER", archer.Name);
            Assert.Equal(5, archer.Line);
            Assert.Equal(3L, Values(archer, "CHIMP_TYPE_ARCHER")["UpkeepPerMonth"]);
            Assert.Equal(2L, Values(archer, "CHIMP_TYPE_ARCHER")["UpkeepPeriodMonths"]);

            TomlEntry spear = entries[2];
            Assert.Equal("CHIMP_TYPE_SPEARMAN", spear.Name);
            Assert.Equal(11, spear.Line);
            Assert.Null(spear.Model);
            Assert.StartsWith("line 12:", spear.Error); // the file's line, not the part's

            TomlEntry pike = entries[3];
            Assert.Equal("CHIMP_TYPE_PIKEMAN", pike.Name);
            Assert.Equal(4L, Values(pike, "CHIMP_TYPE_PIKEMAN")["UpkeepPerMonth"]);
        }

        [Fact]
        public void UnclosedString_DoesNotSwallowTheFollowingEntries()
        {
            string text =
                "[STRUCT_MILL]\n" +
                "Exponent = \"1.5\n" +
                "[STRUCT_INN]\n" +
                "Exponent = 2\n";
            List<TomlEntry> entries = TomlEntries.Read(text);
            Assert.Equal(2, entries.Count);
            Assert.Null(entries[0].Model);
            Assert.Equal("STRUCT_MILL", entries[0].Name);
            Assert.Equal(2L, Values(entries[1], "STRUCT_INN")["Exponent"]);
        }

        [Fact]
        public void BrokenHeader_KeepsTheNameItCanRead()
        {
            List<TomlEntry> entries = TomlEntries.Read("[STRUCT_MILL\nExponent = 1\n[STRUCT_INN]\nExponent = 2\n");
            Assert.Equal(2, entries.Count);
            Assert.Null(entries[0].Model);
            Assert.Equal("STRUCT_MILL", entries[0].Name);
            Assert.NotNull(entries[1].Model);
        }

        [Fact]
        public void HeaderNames_WhitespaceQuotesAndComments()
        {
            List<TomlEntry> entries = TomlEntries.Read("  [ STRUCT_MILL ]  # mill\nExponent = 1\n[\"STRUCT_INN\"]\nExponent = 2\n");
            Assert.Equal("STRUCT_MILL", entries[0].Name);
            Assert.Equal("STRUCT_INN", entries[1].Name);
            Assert.Equal(1L, Values(entries[0], "STRUCT_MILL")["Exponent"]);
            Assert.Equal(2L, Values(entries[1], "STRUCT_INN")["Exponent"]);
        }

        [Fact]
        public void ValueOutsideAnyEntry_IsInTheRootPart()
        {
            List<TomlEntry> entries = TomlEntries.Read("Exponent = 3\n[STRUCT_MILL]\nExponent = 1\n");
            Assert.Null(entries[0].Name);
            Assert.Equal(3L, entries[0].Model["Exponent"]);
        }

        [Fact]
        public void CrlfAndNoTrailingNewline()
        {
            List<TomlEntry> entries = TomlEntries.Read("[STRUCT_MILL]\r\nExponent = 1.5\r\n[STRUCT_INN]\r\nExponent = 2");
            Assert.Equal(2, entries.Count);
            Assert.Equal(1.5, Values(entries[0], "STRUCT_MILL")["Exponent"]);
            Assert.Equal(2L, Values(entries[1], "STRUCT_INN")["Exponent"]);
        }

        [Fact]
        public void EmptyText_NoEntries()
        {
            Assert.Empty(TomlEntries.Read(""));
            Assert.Empty(TomlEntries.Read(null));
        }

        [Fact]
        public void DuplicateKeyInsideOneEntry_IsThatEntrysError()
        {
            List<TomlEntry> entries = TomlEntries.Read("[STRUCT_MILL]\nExponent = 1\nExponent = 2\n[STRUCT_INN]\nExponent = 2\n");
            Assert.Null(entries[0].Model);
            Assert.NotNull(entries[0].Error);
            Assert.NotNull(entries[1].Model);
        }

        [Fact]
        public void SameHeaderTwice_ReadAsTwoEntries_TheCallerDecides()
        {
            // The config classes keep the first and report the second (file not rewritten).
            List<TomlEntry> entries = TomlEntries.Read("[STRUCT_MILL]\nExponent = 1\n[STRUCT_MILL]\nExponent = 2\n");
            Assert.Equal(2, entries.Count);
            Assert.All(entries, e => Assert.NotNull(e.Model));
        }

        // --- Value checks ---

        [Fact]
        public void TryGetNumber_IntegersAndFloatsOnly()
        {
            double d;
            Assert.True(TomlEntries.TryGetNumber(2L, out d)); Assert.Equal(2.0, d);
            Assert.True(TomlEntries.TryGetNumber(1.5, out d)); Assert.Equal(1.5, d);
            Assert.True(TomlEntries.TryGetNumber("1.5", out d)); Assert.Equal(1.5, d); // quoted numbers were read before too
            Assert.False(TomlEntries.TryGetNumber("abc", out d));
            Assert.False(TomlEntries.TryGetNumber("1,5", out d));
            Assert.False(TomlEntries.TryGetNumber(true, out d)); // Convert.ToDouble(true) would have read 1
            Assert.False(TomlEntries.TryGetNumber(new TomlArray(), out d));
            Assert.False(TomlEntries.TryGetNumber(null, out d));
        }

        [Fact]
        public void TryGetInt_WholeNumbers_FloatsRoundedAsBefore()
        {
            int i;
            Assert.True(TomlEntries.TryGetInt(5L, out i)); Assert.Equal(5, i);
            Assert.True(TomlEntries.TryGetInt(-3L, out i)); Assert.Equal(-3, i);
            Assert.True(TomlEntries.TryGetInt(5.0, out i)); Assert.Equal(5, i);
            Assert.True(TomlEntries.TryGetInt(2.5, out i)); Assert.Equal(2, i); // Convert.ToInt32: halves to even
            Assert.True(TomlEntries.TryGetInt(3.5, out i)); Assert.Equal(4, i);
            Assert.False(TomlEntries.TryGetInt(5000000000L, out i));
            Assert.False(TomlEntries.TryGetInt(1e12, out i));
            Assert.False(TomlEntries.TryGetInt(double.NaN, out i));
            Assert.True(TomlEntries.TryGetInt("5", out i)); Assert.Equal(5, i); // quoted whole numbers were read before too
            Assert.False(TomlEntries.TryGetInt("5x", out i));
            Assert.False(TomlEntries.TryGetInt("2.5", out i)); // Convert.ToInt32("2.5") threw before too
            Assert.False(TomlEntries.TryGetInt(false, out i));
        }

        [Fact]
        public void Show_QuotesStrings()
        {
            Assert.Equal("\"5x\"", TomlEntries.Show("5x"));
            Assert.Equal("true", TomlEntries.Show(true));
            Assert.Equal("1.5", TomlEntries.Show(1.5));
            Assert.Equal("a list", TomlEntries.Show(new TomlArray()));
        }

        [Theory]
        [InlineData(-1.0, "-1")]
        [InlineData(0.0, "0")]
        [InlineData(2.0, "2")]
        [InlineData(1.5, "1.5")]
        [InlineData(1.235, "1.235")]   // what 1.1.0 to 1.3.5 wrote for 3 decimals: unchanged, no rewrite churn
        [InlineData(0.0004, "0.0004")] // 1.3.5 and older wrote 0
        [InlineData(double.NaN, "nan")]
        [InlineData(double.PositiveInfinity, "inf")]
        [InlineData(double.NegativeInfinity, "-inf")]
        public void FormatNumber_WritesValidToml(double v, string expected)
        {
            Assert.Equal(expected, TomlEntries.FormatNumber(v));
        }

        [Theory]
        [InlineData(-1.0)]
        [InlineData(1.5)]
        [InlineData(0.0004)]
        [InlineData(1.0 / 3.0)]
        [InlineData(1e20)]
        [InlineData(1e-7)]
        [InlineData(123456.789)]
        [InlineData(double.NaN)]
        [InlineData(double.PositiveInfinity)]
        public void FormatNumber_ReadsBackAsTheSameValue(double v)
        {
            List<TomlEntry> entries = TomlEntries.Read("[STRUCT_MILL]\nExponent = " + TomlEntries.FormatNumber(v) + "\n");
            Assert.NotNull(entries[0].Model);
            double back;
            Assert.True(TomlEntries.TryGetNumber(Values(entries[0], "STRUCT_MILL")["Exponent"], out back));
            Assert.Equal(v, back);
        }

        // --- Problems are logged once ---

        [Fact]
        public void Problems_LoggedOnceWhileTheFileStaysBroken()
        {
            var problems = new TomlProblems();
            var log = new List<string>();

            problems.Begin(); problems.Add("a"); problems.Add("b");
            Assert.Equal(2, problems.End(log.Add));

            problems.Begin(); problems.Add("a"); problems.Add("b"); // next map start, still broken
            Assert.Equal(0, problems.End(log.Add));
            Assert.Equal(2, problems.Count);

            problems.Begin(); problems.Add("a"); problems.Add("c"); // a new problem
            Assert.Equal(1, problems.End(log.Add));

            Assert.Equal(new[] { "a", "b", "c" }, log.ToArray());
        }

        [Fact]
        public void Problems_CleanReadClearsTheRecord()
        {
            var problems = new TomlProblems();
            var log = new List<string>();

            problems.Begin(); problems.Add("a"); problems.End(log.Add);
            problems.Begin(); Assert.Equal(0, problems.End(log.Add)); Assert.Equal(0, problems.Count); // fixed
            problems.Begin(); problems.Add("a"); Assert.Equal(1, problems.End(log.Add));                // broken again
            Assert.Equal(2, log.Count(x => x == "a"));
        }
    }
}
