// UABlackoutPreWarning - warns before scheduled power outages (ZTOE schedule).
// Copyright (C) 2026 Igor Zakharov
// Licensed under the GNU General Public License v3.0 or later. See LICENSE.
//
// Reads the address search form of https://www.ztoe.com.ua/unhooking-search.php (REM -> settlement ->
// street -> house table). Ported from the Android app (data/parser/ZtoeAddressLookup.kt).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace UABlackoutPreWarning.Core
{
    /// <summary>One REM (district office) of Zhytomyroblenergo with its ids on ztoe and on PowerOn.</summary>
    public sealed class RemInfo
    {
        public RemInfo(string slug, int ztoeId, int powerOnOtgId, string nameUk, string nameEn)
        {
            Slug = slug;
            ZtoeId = ztoeId;
            PowerOnOtgId = powerOnOtgId;
            NameUk = nameUk;
            NameEn = nameEn;
        }

        public string Slug { get; private set; }

        /// <summary>The rem_id field of the ztoe form.</summary>
        public int ZtoeId { get; private set; }

        /// <summary>The otg.id filter of the PowerOn API (a different id space: Zhytomyr is 7 on ztoe, 6 on PowerOn).</summary>
        public int PowerOnOtgId { get; private set; }

        public string NameUk { get; private set; }
        public string NameEn { get; private set; }
    }

    /// <summary>The 19 REMs (Android spec/rems.json, checked against both sites on 2026-11-13).</summary>
    public static class Rems
    {
        public static readonly RemInfo[] All =
        {
            new RemInfo("zhytomyr", 7, 6, "Житомирський", "Zhytomyr"),
            new RemInfo("berdychiv", 3, 3, "Бердичівський", "Berdychiv"),
            new RemInfo("korosten", 9, 7, "Коростенський", "Korosten"),
            new RemInfo("zviahel", 16, 11, "Звягельський", "Zviahel"),
            new RemInfo("malyn", 14, 10, "Малинський", "Malyn"),
            new RemInfo("radomyshl", 20, 15, "Радомишльський", "Radomyshl"),
            new RemInfo("andrushivka", 1, 1, "Андрушівський", "Andrushivka"),
            new RemInfo("baranivka", 2, 2, "Баранівський", "Baranivka"),
            new RemInfo("brusyliv", 4, 4, "Брусилівський", "Brusyliv"),
            new RemInfo("korostyshiv", 11, 8, "Коростишівський", "Korostyshiv"),
            new RemInfo("liubar", 13, 9, "Любарський", "Liubar"),
            new RemInfo("ovruch", 17, 12, "Овруцький", "Ovruch"),
            new RemInfo("olevsk", 18, 13, "Олевський", "Olevsk"),
            new RemInfo("popilnia", 19, 14, "Попільнянський", "Popilnia"),
            new RemInfo("pulyny", 23, 17, "Пулинський", "Pulyny"),
            new RemInfo("romaniv", 21, 16, "Романівський", "Romaniv"),
            new RemInfo("khoroshiv", 5, 5, "Хорошівський", "Khoroshiv"),
            new RemInfo("cherniakhiv", 24, 18, "Черняхівський", "Cherniakhiv"),
            new RemInfo("chudniv", 25, 19, "Чуднівський", "Chudniv")
        };

        public static RemInfo ByZtoeId(int id)
        {
            foreach (var r in All)
            {
                if (r.ZtoeId == id) return r;
            }
            return null;
        }
    }

    /// <summary>An option of a select on the ztoe form.</summary>
    public sealed class ZtoeOption
    {
        public ZtoeOption(int id, string label)
        {
            Id = id;
            Label = label;
        }

        public int Id { get; private set; }
        public string Label { get; private set; }

        public override string ToString()
        {
            return Label;
        }
    }

    /// <summary>A street of one settlement; duplicate spellings on ztoe are merged into one street with all their ids.</summary>
    public sealed class ZtoeStreet
    {
        public ZtoeStreet(string name, IList<int> ids)
        {
            Name = name;
            Ids = new List<int>(ids);
        }

        public string Name { get; private set; }

        /// <summary>The vulica_id values of every spelling, in discovery order.</summary>
        public List<int> Ids { get; private set; }

        public override string ToString()
        {
            return Name;
        }
    }

    /// <summary>A house of one street with its queue variants (usually one).</summary>
    public sealed class ZtoeHouse
    {
        public ZtoeHouse(string name, IList<HouseVariant> variants)
        {
            Name = name;
            Variants = HouseVariants.Ordered(variants);
        }

        public string Name { get; private set; }

        /// <summary>Households first (spec/ADDRESS_KEY.md section 6).</summary>
        public List<HouseVariant> Variants { get; private set; }

        public override string ToString()
        {
            return Name;
        }
    }

    /// <summary>Parsers for the ztoe address search pages (windows-1251, decoded by the caller).</summary>
    public static class ZtoeAddressParser
    {
        /// <summary>Where the schedule grid starts; the address table comes before it.</summary>
        private const string ScheduleMarker = "Графіки погодинних відключень";

        private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(5);
        private static readonly Regex OptionTag = new Regex(@"<option\s+value=[""']?(\d+)[""']?[^>]*>([\s\S]*?)</option>",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout);
        private static readonly Regex Row = new Regex(@"<tr\b[^>]*>([\s\S]*?)</tr>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout);
        private static readonly Regex Cell = new Regex(@"<(?:td|th)\b[^>]*>([\s\S]*?)</(?:td|th)>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout);
        private static readonly Regex Tag = new Regex(@"<[^>]*>", RegexOptions.CultureInvariant, RegexTimeout);
        private static readonly Regex Spaces = new Regex(@"[\s ]+", RegexOptions.CultureInvariant);
        private static readonly Regex NonDigit = new Regex(@"[^0-9]", RegexOptions.CultureInvariant);
        private static readonly Regex Parens = new Regex(@"\([^)]*\)", RegexOptions.CultureInvariant);
        private static readonly Regex CityPrefix = new Regex(@"^(?:(?:м|с|смт)\.\s*|(?:місто|село|смт|селище)\s+)", RegexOptions.CultureInvariant);
        private static readonly Regex LeadingNumber = new Regex(@"^\d+", RegexOptions.CultureInvariant);

        /// <summary>The options of the select named <paramref name="name"/> ("rem_id", "naspunkt_id", "vulica_id").</summary>
        public static List<ZtoeOption> ParseOptions(string html, string name)
        {
            var list = new List<ZtoeOption>();
            if (string.IsNullOrEmpty(html)) return list;
            var select = new Regex(@"<select[^>]*name=[""']?" + Regex.Escape(name) + @"[""']?[^>]*>([\s\S]*?)</select>",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout).Match(html);
            if (!select.Success) return list;
            var seen = new HashSet<int>();
            foreach (Match m in OptionTag.Matches(select.Groups[1].Value))
            {
                int id;
                if (!int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out id) || id <= 0) continue;
                var label = CleanText(m.Groups[2].Value);
                if (label.Length == 0 || label.IndexOf("Оберіть", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                if (seen.Add(id)) list.Add(new ZtoeOption(id, label));
            }
            return list;
        }

        /// <summary>Settlement labels as people write them: "місто Житомир" -> "м. Житомир", "село X" -> "с. X".</summary>
        public static string FormatSettlement(string label)
        {
            var s = (label ?? "").Trim();
            if (s.StartsWith("місто ", StringComparison.OrdinalIgnoreCase)) return "м. " + s.Substring(6).Trim();
            if (s.StartsWith("село ", StringComparison.OrdinalIgnoreCase)) return "с. " + s.Substring(5).Trim();
            return s;
        }

        /// <summary>The settlement name without its type word, as PowerOn names cities ("м. Житомир" -> "Житомир").</summary>
        public static string BareCityName(string label)
        {
            var s = Parens.Replace(TextNorm.DecodeEntities(label ?? "").Trim(), " ").Trim();
            var prefix = CityPrefix.Match(s.ToLowerInvariant());      // the prefixes are lower-case words
            if (prefix.Success) s = s.Substring(prefix.Length);
            return Spaces.Replace(s, " ").Trim();
        }

        /// <summary>A comparison key for settlement names on ztoe and PowerOn (type word, case and apostrophes ignored).</summary>
        public static string CityKey(string raw)
        {
            var s = TextNorm.DecodeEntities(raw ?? "").ToLowerInvariant();
            s = Parens.Replace(s, " ");
            s = CityPrefix.Replace(s.Trim(), "");
            s = TextNorm.RemoveApostrophes(s);
            return Spaces.Replace(s, " ").Trim();
        }

        /// <summary>Street options merged by <see cref="StreetKey"/>: one street per key with all its ids, first name kept.</summary>
        public static List<ZtoeStreet> MergeStreets(IEnumerable<ZtoeOption> options)
        {
            var result = new List<ZtoeStreet>();
            var byKey = new Dictionary<string, ZtoeStreet>(StringComparer.Ordinal);
            foreach (var o in options)
            {
                var key = StreetKey.Of(o.Label);
                if (key.Length == 0) continue;
                ZtoeStreet street;
                if (byKey.TryGetValue(key, out street))
                {
                    if (!street.Ids.Contains(o.Id)) street.Ids.Add(o.Id);
                    continue;
                }
                street = new ZtoeStreet(o.Label.Trim(), new[] { o.Id });
                byKey[key] = street;
                result.Add(street);
            }
            return result;
        }

        /// <summary>One row of the ztoe house table.</summary>
        public sealed class HouseRow
        {
            public string Street;
            public List<string> Houses;
            public string Queue;        // "5.2" or "" with a status text
            public string Status;
            public string Consumer;     // raw 7th column, or null
        }

        /// <summary>Every house row of a search result page (the address table before the schedule grid).</summary>
        public static List<HouseRow> ParseRows(string html)
        {
            var rows = new List<HouseRow>();
            if (string.IsNullOrEmpty(html)) return rows;
            int end = html.IndexOf(ScheduleMarker, StringComparison.Ordinal);
            var section = end >= 0 ? html.Substring(0, end) : html;
            foreach (Match tr in Row.Matches(section))
            {
                var inner = tr.Groups[1].Value;
                if (inner.IndexOf("<select", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    inner.IndexOf("<input", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    continue;
                }
                var cells = new List<string>();
                foreach (Match td in Cell.Matches(inner)) cells.Add(CleanText(td.Groups[1].Value));
                if (cells.Count < 5) continue;
                if (cells[0].ToLowerInvariant() == "рем" || cells[2].ToLowerInvariant().Contains("назва вулиці")) continue;
                var street = cells[2].Trim();
                var houses = SplitHouses(cells[3]);
                if (street.Length == 0 || houses.Count == 0) continue;

                var col4 = cells[4].Trim();
                var col5 = cells.Count >= 6 ? cells[5].Trim() : "";
                var queue = NonDigit.Replace(col4, "") + "." + NonDigit.Replace(col5, "");
                var row = new HouseRow();
                row.Street = street;
                row.Houses = houses;
                if (IsQueue(queue))
                {
                    row.Queue = queue;
                }
                else if (col4.Length > 3)
                {
                    row.Queue = "";
                    row.Status = col4;
                }
                else
                {
                    continue;
                }
                for (int i = cells.Count - 1; i >= 4; i--)
                {
                    if (cells[i].IndexOf("споживач", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        row.Consumer = cells[i];
                        break;
                    }
                }
                rows.Add(row);
            }
            return rows;
        }

        /// <summary>
        /// The houses of <paramref name="streetName"/> on a page requested for that street. Rows are kept when their
        /// street has the same <see cref="StreetKey"/> (or the same name without the type word); when no row matches,
        /// all rows are used, because the page was requested for this street. Houses are merged by
        /// <see cref="HouseKey"/> (first spelling kept) and sorted by number.
        /// </summary>
        public static List<ZtoeHouse> ParseHouses(string html, string streetName)
        {
            var rows = ParseRows(html);
            var key = StreetKey.Of(streetName ?? "");
            var bare = StreetKey.Bare(key);
            var matched = rows.FindAll(delegate(HouseRow r)
            {
                var k = StreetKey.Of(r.Street);
                if (k == key) return true;
                var b = StreetKey.Bare(k);
                return bare.Length > 0 && b == bare && (k == b || key == bare);   // one side without a type word
            });
            if (matched.Count == 0) matched = rows;
            return BuildHouses(matched);
        }

        /// <summary>Folds table rows into houses (one per <see cref="HouseKey"/>) with their variants, sorted by number.</summary>
        public static List<ZtoeHouse> BuildHouses(IEnumerable<HouseRow> rows)
        {
            var names = new Dictionary<string, string>(StringComparer.Ordinal);
            var variants = new Dictionary<string, List<HouseVariant>>(StringComparer.Ordinal);
            var order = new List<string>();
            foreach (var row in rows)
            {
                foreach (var h in row.Houses)
                {
                    var k = HouseKey.Of(h);
                    if (k.Length == 0) continue;
                    List<HouseVariant> list;
                    if (!variants.TryGetValue(k, out list))
                    {
                        list = new List<HouseVariant>();
                        names[k] = h.Trim();
                        order.Add(k);
                    }
                    variants[k] = HouseVariants.Add(list, row.Queue, row.Status, row.Consumer);
                }
            }
            var houses = new List<ZtoeHouse>();
            foreach (var k in order) houses.Add(new ZtoeHouse(names[k], variants[k]));
            SortHouses(houses);
            return houses;
        }

        /// <summary>Natural order: "2" before "10", "3А" after "3".</summary>
        public static void SortHouses(List<ZtoeHouse> houses)
        {
            var indexed = new List<KeyValuePair<int, ZtoeHouse>>();
            for (int i = 0; i < houses.Count; i++) indexed.Add(new KeyValuePair<int, ZtoeHouse>(i, houses[i]));
            indexed.Sort(delegate(KeyValuePair<int, ZtoeHouse> a, KeyValuePair<int, ZtoeHouse> b)
            {
                int c = CompareHouse(a.Value.Name, b.Value.Name);
                return c != 0 ? c : a.Key.CompareTo(b.Key);
            });
            houses.Clear();
            foreach (var pair in indexed) houses.Add(pair.Value);
        }

        private static int CompareHouse(string a, string b)
        {
            var ka = HouseKey.Of(a);
            var kb = HouseKey.Of(b);
            var na = LeadingNumber.Match(ka);
            var nb = LeadingNumber.Match(kb);
            if (na.Success && nb.Success)
            {
                long x, y;
                long.TryParse(na.Value.Length > 15 ? na.Value.Substring(0, 15) : na.Value, NumberStyles.None, CultureInfo.InvariantCulture, out x);
                long.TryParse(nb.Value.Length > 15 ? nb.Value.Substring(0, 15) : nb.Value, NumberStyles.None, CultureInfo.InvariantCulture, out y);
                if (x != y) return x.CompareTo(y);
                return string.CompareOrdinal(ka.Substring(na.Length), kb.Substring(nb.Length));
            }
            if (na.Success != nb.Success) return na.Success ? -1 : 1;
            return string.CompareOrdinal(ka, kb);
        }

        /// <summary>The house of <paramref name="houses"/> with the key of <paramref name="house"/>, or null.</summary>
        public static ZtoeHouse FindHouse(IEnumerable<ZtoeHouse> houses, string house)
        {
            var key = HouseKey.Of(house);
            if (key.Length == 0) return null;
            foreach (var h in houses)
            {
                if (HouseKey.Of(h.Name) == key) return h;
            }
            return null;
        }

        public static bool IsQueue(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length != 3 || value[1] != '.') return false;
            return value[0] >= '1' && value[0] <= '6' && (value[2] == '1' || value[2] == '2');
        }

        private static List<string> SplitHouses(string field)
        {
            var list = new List<string>();
            foreach (var part in (field ?? "").Split(',', ';'))
            {
                var h = part.Trim();
                if (h.Length > 0 && !h.Equals("будинки", StringComparison.OrdinalIgnoreCase)) list.Add(h);
            }
            return list;
        }

        /// <summary>Tags removed, entities decoded, white space collapsed.</summary>
        public static string CleanText(string raw)
        {
            var s = Tag.Replace(raw ?? "", " ");
            s = TextNorm.DecodeEntities(s);
            return Spaces.Replace(s, " ").Trim();
        }
    }
}
