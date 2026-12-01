// UABlackoutPreWarning - warns before scheduled power outages (ZTOE schedule).
// Copyright (C) 2026 Igor Zakharov
// Licensed under the GNU General Public License v3.0 or later. See LICENSE.
//
// Emergency outages and planned repair works from the PowerOn API of Zhytomyroblenergo
// (https://api-ztoe-poweron.inneti.net/api). Ported from the Android app (core/PowerOnMapper.kt,
// data/poweron/PowerOnClient.kt; spec/POWERON_API.md).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace UABlackoutPreWarning.Core
{
    /// <summary>One row of pw_accidents / pw_accident_planeds, reduced to plain types.</summary>
    public sealed class PowerOnRow
    {
        public long Id;
        public long? CityId;
        public string CityName = "";
        public long? StreetId;
        public string StreetName = "";
        public string DateEvent = "";
        public string DatePlanIn = "";
        public string Koment;
        /// <summary>2 = a mirror of the hourly schedule; anything else (or absent) is a real emergency. Absent on repair works.</summary>
        public long? SwitchSubReason;
        /// <summary>Comma separated houses on the street.</summary>
        public string BuildingNames = "";
    }

    /// <summary>An emergency for one house, as PowerOn lists it now.</summary>
    public sealed class EmergencyRecord
    {
        public EmergencyRecord(string id, DateTime start, DateTime? estimatedEnd, string label)
        {
            Id = id;
            Start = start;
            EstimatedEnd = estimatedEnd;
            Label = label;
        }

        /// <summary>"pw_" + start ("pw_2026-11-12T21:08"): depends only on the start.</summary>
        public string Id { get; private set; }
        public DateTime Start { get; private set; }
        public DateTime? EstimatedEnd { get; private set; }
        public string Label { get; private set; }
    }

    /// <summary>Planned repair works for one house ("Можливі планові роботи"): shown, never announced.</summary>
    public sealed class RepairWork
    {
        public RepairWork(string id, DateTime start, DateTime end, string label)
        {
            Id = id;
            Start = start;
            End = end;
            Label = label;
        }

        public string Id { get; private set; }
        public DateTime Start { get; private set; }
        public DateTime End { get; private set; }
        public string Label { get; private set; }
    }

    /// <summary>An id and a name of pw_cities / pw_streets.</summary>
    public sealed class PowerOnName
    {
        public PowerOnName(long id, string name)
        {
            Id = id;
            Name = name;
        }

        public long Id { get; private set; }
        public string Name { get; private set; }
    }

    public static class PowerOn
    {
        public const string BaseUrl = "https://api-ztoe-poweron.inneti.net/api";
        public const string Accept = "application/ld+json";

        private static readonly Regex Iso = new Regex(@"^\s*(\d{4})-(\d{2})-(\d{2})[T ](\d{2}):(\d{2})(?::\d{2}(?:\.\d+)?)?",
            RegexOptions.CultureInvariant);

        /// <summary>
        /// PowerOn timestamps look like "2026-11-12T22:04:40+00:00" but are Kyiv wall-clock time with a wrong
        /// offset label, so the offset is dropped, never converted. Minute precision; null when invalid.
        /// </summary>
        public static DateTime? ParseTime(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return null;
            var m = Iso.Match(raw);
            if (!m.Success) return null;
            int y = Int(m, 1), mo = Int(m, 2), d = Int(m, 3), h = Int(m, 4), mi = Int(m, 5);
            if (mo < 1 || mo > 12 || d < 1 || d > DateTime.DaysInMonth(Math.Max(1, Math.Min(9999, y)), mo) || h > 23 || mi > 59 || y < 1)
            {
                return null;
            }
            return new DateTime(y, mo, d, h, mi, 0, DateTimeKind.Unspecified);
        }

        private static int Int(Match m, int group)
        {
            return int.Parse(m.Groups[group].Value, NumberStyles.None, CultureInfo.InvariantCulture);
        }

        /// <summary>The text form of a time used in ids and keys: "2026-11-12T21:08".</summary>
        public static string Stamp(DateTime t)
        {
            return t.ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture);
        }

        public static DateTime? ParseStamp(string s)
        {
            DateTime t;
            if (s != null && DateTime.TryParseExact(s, "yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out t)) return t;
            return null;
        }

        // ---- JSON ------------------------------------------------------------------------

        /// <summary>
        /// The row array of an answer: "hydra:member" of an ld+json collection, or a plain top-level array.
        /// Throws <see cref="FormatException"/> for anything else, so a broken answer is never "no outage".
        /// </summary>
        public static List<object> Members(string json)
        {
            var root = Json.Parse(json);
            var array = Json.AsArray(root);
            if (array != null) return array;
            var obj = Json.AsObject(root);
            if (obj != null)
            {
                var members = Json.AsArray(Json.Get(obj, "hydra:member")) ?? Json.AsArray(Json.Get(obj, "member"));
                if (members != null) return members;
            }
            throw new FormatException("The answer has no row list.");
        }

        public static List<PowerOnRow> ParseRows(string json)
        {
            var rows = new List<PowerOnRow>();
            foreach (var item in Members(json))
            {
                var o = Json.AsObject(item);
                if (o == null) continue;
                rows.Add(RowFromMap(o));
            }
            return rows;
        }

        /// <summary>A row from its JSON object (the nested API shape or the flat shape of the test vectors).</summary>
        public static PowerOnRow RowFromMap(Dictionary<string, object> o)
        {
            var r = new PowerOnRow();
            r.Id = Json.GetLong(o, "id") ?? 0;
            var city = Json.AsObject(Json.Get(o, "city"));
            var street = Json.AsObject(Json.Get(o, "street"));
            r.CityId = city != null ? Json.GetLong(city, "id") : Json.GetLong(o, "cityId");
            r.CityName = (city != null ? Json.GetString(city, "name") : Json.GetString(o, "cityName")) ?? "";
            r.StreetId = street != null ? Json.GetLong(street, "id") : Json.GetLong(o, "streetId");
            r.StreetName = (street != null ? Json.GetString(street, "name") : Json.GetString(o, "streetName")) ?? "";
            r.DateEvent = Json.GetString(o, "dateEvent") ?? "";
            r.DatePlanIn = Json.GetString(o, "datePlanIn") ?? "";
            r.Koment = Json.GetString(o, "koment");
            r.SwitchSubReason = Json.ToLong(Json.Get(o, "switchSubReason"));
            r.BuildingNames = Json.GetString(o, "buildingNames") ?? "";
            return r;
        }

        /// <summary>Ids and names of pw_cities or pw_streets.</summary>
        public static List<PowerOnName> ParseNames(string json)
        {
            var list = new List<PowerOnName>();
            foreach (var item in Members(json))
            {
                var o = Json.AsObject(item);
                if (o == null) continue;
                var id = Json.GetLong(o, "id");
                var name = Json.GetString(o, "name");
                if (id.HasValue && name != null) list.Add(new PowerOnName(id.Value, name));
            }
            return list;
        }

        // ---- rows to outages --------------------------------------------------------------

        /// <summary>
        /// Real emergencies for <paramref name="house"/> (switchSubReason != 2), merged per start time; records whose
        /// times overlap or touch are one outage (operators re-register an ongoing outage when its estimate runs out).
        /// </summary>
        public static List<EmergencyRecord> EmergencyRecordsFor(IEnumerable<PowerOnRow> rows, string house)
        {
            var byId = new Dictionary<string, EmergencyRecord>(StringComparer.Ordinal);
            var order = new List<string>();
            foreach (var row in rows)
            {
                if (row.SwitchSubReason == 2) continue;
                if (!HouseKey.ListContains(row.BuildingNames, house)) continue;
                var start = ParseTime(row.DateEvent);
                if (!start.HasValue) continue;
                var est = ParseTime(row.DatePlanIn);
                if (est.HasValue && est.Value <= start.Value) est = null;
                var id = "pw_" + Stamp(start.Value);
                var label = Label(row.Koment);
                EmergencyRecord old;
                if (!byId.TryGetValue(id, out old))
                {
                    byId[id] = new EmergencyRecord(id, start.Value, est, label);
                    order.Add(id);
                }
                else
                {
                    byId[id] = new EmergencyRecord(id, old.Start, Later(old.EstimatedEnd, est), old.Label ?? label);
                }
            }
            var sorted = new List<EmergencyRecord>();
            foreach (var id in order) sorted.Add(byId[id]);
            StableSort(sorted, delegate(EmergencyRecord a, EmergencyRecord b) { return a.Start.CompareTo(b.Start); });

            var merged = new List<EmergencyRecord>();
            foreach (var rec in sorted)
            {
                var last = merged.Count > 0 ? merged[merged.Count - 1] : null;
                if (last != null && (!last.EstimatedEnd.HasValue || rec.Start <= last.EstimatedEnd.Value))
                {
                    merged[merged.Count - 1] = new EmergencyRecord(last.Id, last.Start, Later(last.EstimatedEnd, rec.EstimatedEnd), last.Label ?? rec.Label);
                }
                else
                {
                    merged.Add(rec);
                }
            }
            return merged;
        }

        /// <summary>Planned repair works for <paramref name="house"/>; works that start after tomorrow are dropped.</summary>
        public static List<RepairWork> RepairWorksFor(IEnumerable<PowerOnRow> rows, string house, DateTime today)
        {
            var byId = new Dictionary<string, RepairWork>(StringComparer.Ordinal);
            var order = new List<string>();
            var limit = today.Date.AddDays(2);
            foreach (var row in rows)
            {
                if (!HouseKey.ListContains(row.BuildingNames, house)) continue;
                var start = ParseTime(row.DateEvent);
                var end = ParseTime(row.DatePlanIn);
                if (!start.HasValue || !end.HasValue) continue;
                if (end.Value <= start.Value || start.Value >= limit) continue;
                var id = "repair_" + Stamp(start.Value);
                var label = Label(row.Koment);
                RepairWork old;
                if (!byId.TryGetValue(id, out old))
                {
                    byId[id] = new RepairWork(id, start.Value, end.Value, label);
                    order.Add(id);
                }
                else
                {
                    byId[id] = new RepairWork(id, old.Start, end.Value > old.End ? end.Value : old.End, old.Label ?? label);
                }
            }
            var result = new List<RepairWork>();
            foreach (var id in order) result.Add(byId[id]);
            StableSort(result, delegate(RepairWork a, RepairWork b) { return a.Start.CompareTo(b.Start); });
            return result;
        }

        private static string Label(string koment)
        {
            if (koment == null) return null;
            var t = koment.Trim();
            return t.Length > 0 ? t : null;
        }

        private static DateTime? Later(DateTime? a, DateTime? b)
        {
            if (!a.HasValue) return b;
            if (!b.HasValue) return a;
            return a.Value >= b.Value ? a : b;
        }

        internal static void StableSort<T>(List<T> list, Comparison<T> compare)
        {
            var indexed = new List<KeyValuePair<int, T>>();
            for (int i = 0; i < list.Count; i++) indexed.Add(new KeyValuePair<int, T>(i, list[i]));
            indexed.Sort(delegate(KeyValuePair<int, T> x, KeyValuePair<int, T> y)
            {
                int c = compare(x.Value, y.Value);
                return c != 0 ? c : x.Key.CompareTo(y.Key);
            });
            list.Clear();
            foreach (var pair in indexed) list.Add(pair.Value);
        }

        // ---- query URLs ----------------------------------------------------------------------

        /// <summary>Real emergencies of the given streets (mirror rows with switchSubReason 2 are not asked for).</summary>
        public static string AccidentsUrl(IEnumerable<long> streetIds)
        {
            return BaseUrl + "/pw_accidents?" + Ids("street.id", streetIds) +
                   "&switchSubReason%5B%5D=0&switchSubReason%5B%5D=1&switchSubReason%5B%5D=3&pagination=false";
        }

        /// <summary>Repair works of the given streets that end today or later.</summary>
        public static string RepairsUrl(IEnumerable<long> streetIds, DateTime today)
        {
            return BaseUrl + "/pw_accident_planeds?" + Ids("street.id", streetIds) +
                   "&datePlanIn%5Bafter%5D=" + today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "&pagination=false";
        }

        public static string CitiesUrl(string bareName, int otgId)
        {
            var url = BaseUrl + "/pw_cities?name=" + Uri.EscapeDataString(bareName ?? "") + "&pagination=false";
            if (otgId > 0) url += "&otg.id=" + otgId.ToString(CultureInfo.InvariantCulture);
            return url;
        }

        public static string StreetsUrl(IEnumerable<long> cityIds)
        {
            return BaseUrl + "/pw_streets?" + Ids("city.id", cityIds) + "&pagination=false";
        }

        private static string Ids(string name, IEnumerable<long> ids)
        {
            var parts = new List<string>();
            foreach (var id in ids) parts.Add(name + "%5B%5D=" + id.ToString(CultureInfo.InvariantCulture));
            return string.Join("&", parts.ToArray());
        }
    }
}
