// Core/TomlEntries.cs
//
// PURPOSE: Reads a config TOML file entry by entry, so one broken entry never costs the others
//   (FWP-F-06, since 1.3.4). Up to 1.3.3 one syntax or type error anywhere made the whole file
//   count as unreadable, every value fell back to its default, and the next map start rewrote the
//   file from those defaults: every value the user had entered was lost.
//
// HOW: an entry is a [table] header line plus the lines up to the next header; the lines before
//   the first header are the root part (normally only comments). Each part is parsed on its own
//   with Tomlyn, so a syntax error (an unclosed string, a stray character) makes only its own
//   entry invalid. Values are then checked one by one by the config classes, with the helpers
//   below; TomlProblems collects what was wrong and logs each problem once.
//
// The config classes never rewrite a file that had any problem (Config/ProductionCostConfig.cs,
//   Config/UpkeepConfig.cs), so the user's text, broken line included, stays as it is until fixed.
//
// LIMITS: a header is any line whose first non-blank character is '['. A multi-line array or
//   string whose continuation line starts with '[' would be split there; that only makes the entry
//   count as broken (logged, file not rewritten), never loses a value. The plugin's files hold no
//   such values.
//
// PURE LOGIC: no game, BepInEx or Script Extender types (Tomlyn only); unit tested in
//   tests/CrusaderDEHandicap.Tests. Runs at plugin start and at mission builds, never per event.
//
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Tomlyn;
using Tomlyn.Model;
using Tomlyn.Syntax;

namespace CrusaderDEHandicap.Core
{
    /// <summary>One part of a TOML file: a [table] and its lines, or the root part before the first table.</summary>
    internal sealed class TomlEntry
    {
        /// <summary>The header's table name as written (quotes removed); null for the root part.</summary>
        internal string Name;

        /// <summary>1-based line of the header; 1 for the root part.</summary>
        internal int Line;

        /// <summary>The part's contents when it parsed; null when it did not.</summary>
        internal TomlTable Model;

        /// <summary>Why the part did not parse (first parser message, with the file's line number).</summary>
        internal string Error;
    }

    internal static class TomlEntries
    {
        /// <summary>Splits <paramref name="text"/> into its root part and one part per [table] header, each parsed on its own.</summary>
        internal static List<TomlEntry> Read(string text)
        {
            var entries = new List<TomlEntry>();
            if (string.IsNullOrEmpty(text)) return entries;

            string[] lines = text.Split('\n');
            var part = new StringBuilder();
            int partStart = 0; // 0-based line index of the part's first line
            string partName = null;

            for (int i = 0; i <= lines.Length; i++)
            {
                bool end = i == lines.Length;
                if (!end && !IsHeader(lines[i]))
                {
                    part.Append(lines[i]).Append('\n');
                    continue;
                }

                if (partName != null || part.Length > 0)
                    entries.Add(ParsePart(part.ToString(), partStart, partName));

                if (end) break;
                part.Clear();
                part.Append(lines[i]).Append('\n');
                partStart = i;
                partName = HeaderName(lines[i]);
            }
            return entries;
        }

        private static bool IsHeader(string line)
        {
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (c == ' ' || c == '\t' || c == '\r') continue;
                return c == '[';
            }
            return false;
        }

        /// <summary>The table name between the brackets, as far as it can be read; quotes removed.</summary>
        private static string HeaderName(string line)
        {
            string s = line.Trim();
            int hash = s.IndexOf('#');
            if (hash >= 0) s = s.Substring(0, hash).TrimEnd();
            s = s.TrimStart('[').TrimEnd(']').Trim();
            if (s.Length >= 2 && (s[0] == '"' || s[0] == '\'') && s[s.Length - 1] == s[0])
                s = s.Substring(1, s.Length - 2);
            return s;
        }

        private static TomlEntry ParsePart(string partText, int partStart, string name)
        {
            var entry = new TomlEntry { Name = name, Line = partStart + 1 };
            try
            {
                DocumentSyntax doc = Toml.Parse(partText);
                if (doc.HasErrors)
                {
                    entry.Error = Describe(doc.Diagnostics, partStart);
                    return entry;
                }
                entry.Model = Toml.ToModel(doc);
            }
            catch (Exception ex)
            {
                entry.Model = null;
                entry.Error = ex.Message;
            }
            return entry;
        }

        private static string Describe(DiagnosticsBag diagnostics, int partStart)
        {
            for (int i = 0; i < diagnostics.Count; i++)
            {
                DiagnosticMessage d = diagnostics[i];
                if (d.Kind != DiagnosticMessageKind.Error) continue;
                int line = partStart + d.Span.Start.Line + 1; // TextPosition.Line is zero-based
                return string.Format(CultureInfo.InvariantCulture, "line {0}: {1}", line, d.Message);
            }
            return "parse error";
        }

        // --- Value checks (TOML integers arrive as long, floats as double) ---

        /// <summary>
        /// A TOML integer or float, or a quoted number ("1.5"), which 1.3.3 and older also read.
        /// Booleans (which 1.3.3 read as 1 or 0), dates, arrays, tables and other text are not numbers.
        /// </summary>
        internal static bool TryGetNumber(object value, out double result)
        {
            if (value is long l) { result = l; return true; }
            if (value is double d) { result = d; return true; }
            if (value is string s && double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out result))
                return true;
            result = 0;
            return false;
        }

        /// <summary>
        /// A TOML integer in int range, a float rounded the way 1.3.3 and older read it
        /// (Convert.ToInt32: to nearest, halves to even), or a quoted whole number ("5"), which
        /// 1.3.3 also read. Anything else (booleans included) is not a whole number.
        /// </summary>
        internal static bool TryGetInt(object value, out int result)
        {
            if (value is long l)
            {
                if (l >= int.MinValue && l <= int.MaxValue) { result = (int)l; return true; }
            }
            else if (value is double d)
            {
                if (!double.IsNaN(d) && d >= int.MinValue - 0.5 && d < int.MaxValue + 0.5)
                {
                    result = Convert.ToInt32(d, CultureInfo.InvariantCulture);
                    return true;
                }
            }
            else if (value is string s && int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out result))
            {
                return true;
            }
            result = 0;
            return false;
        }

        /// <summary>
        /// A number written back into a TOML file so that it reads back as the same value, in valid
        /// TOML: whole numbers as integers, others in round-trip form, nan and inf in TOML's
        /// spelling (since 1.3.6). Up to 1.3.5 a value was rounded to 3 decimals (0.0004 became 0), a
        /// huge whole number overflowed, and nan or inf came out as text TOML cannot read, which then
        /// broke that entry (up to 1.3.3, the whole file).
        /// </summary>
        internal static string FormatNumber(double v)
        {
            if (double.IsNaN(v)) return "nan";
            if (double.IsPositiveInfinity(v)) return "inf";
            if (double.IsNegativeInfinity(v)) return "-inf";
            if (v == Math.Floor(v) && Math.Abs(v) < 1e15)
                return ((long)v).ToString(CultureInfo.InvariantCulture);
            return v.ToString("R", CultureInfo.InvariantCulture);
        }

        /// <summary>The value as the user wrote it, for a log line (strings quoted).</summary>
        internal static string Show(object value)
        {
            if (value == null) return "nothing";
            if (value is string s) return "\"" + s + "\"";
            if (value is bool b) return b ? "true" : "false";
            if (value is TomlTable) return "a table";
            if (value is TomlArray || value is TomlTableArray) return "a list";
            return Convert.ToString(value, CultureInfo.InvariantCulture);
        }
    }

    /// <summary>
    /// The problems found in one config file, logged once each: a problem already logged is not
    /// logged again while the file keeps having problems; once the file reads cleanly the record is
    /// cleared, so a later problem is logged again.
    /// </summary>
    internal sealed class TomlProblems
    {
        private readonly HashSet<string> _logged = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<string> _current = new List<string>();

        /// <summary>Problems found by the current read.</summary>
        internal int Count => _current.Count;

        /// <summary>Starts a new read of the file.</summary>
        internal void Begin() => _current.Clear();

        /// <summary>Records a problem of the current read.</summary>
        internal void Add(string problem) => _current.Add(problem);

        /// <summary>
        /// Ends the read. Calls <paramref name="log"/> for each problem not logged before, and returns
        /// how many that were. A clean read clears the record.
        /// </summary>
        internal int End(Action<string> log)
        {
            if (_current.Count == 0)
            {
                _logged.Clear();
                return 0;
            }
            int fresh = 0;
            for (int i = 0; i < _current.Count; i++)
            {
                if (!_logged.Add(_current[i])) continue;
                log(_current[i]);
                fresh++;
            }
            return fresh;
        }
    }
}
