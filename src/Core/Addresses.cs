// UABlackoutPreWarning - warns before scheduled power outages (ZTOE schedule).
// Copyright (C) 2026 Igor Zakharov
// Licensed under the GNU General Public License v3.0 or later. See LICENSE.
//
// Saved addresses (up to 5), each an address with its queue or a queue only, with its own planned and
// emergency switches. Ported from the Android app (core/Subscriptions.kt; spec/SUBSCRIPTIONS.md),
// without the primary mark: the first address is the main one (tray icon and tooltip).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace UABlackoutPreWarning.Core
{
    /// <summary>One saved address, or a queue without an address.</summary>
    public sealed class SavedAddress
    {
        public const int MaxLabelLength = 40;
        private static readonly Regex IdPattern = new Regex("^[a-z0-9]{4,32}$", RegexOptions.CultureInvariant);
        private static readonly Random IdRandom = new Random();

        public SavedAddress()
        {
            Id = NewId();
            Label = "";
            StreetIds = new List<int>();
            Consumers = new List<string>();
            PowerOnCityIds = new List<long>();
            PowerOnStreetIds = new List<long>();
            Planned = true;
            Emergency = true;
        }

        /// <summary>Stable id (8 random letters and digits); never reused.</summary>
        public string Id { get; set; }

        /// <summary>The user's name for it ("Дім"); empty = automatic (<see cref="DisplayLabel"/>).</summary>
        public string Label { get; set; }

        /// <summary>ztoe rem_id; 0 for a queue without an address.</summary>
        public int RemId { get; set; }
        public int SettlementId { get; set; }
        /// <summary>"м. Житомир".</summary>
        public string SettlementName { get; set; }
        /// <summary>vulica_id of every spelling of the street.</summary>
        public List<int> StreetIds { get; private set; }
        /// <summary>"вул. Київська"; kept when a later check cannot find the street.</summary>
        public string StreetName { get; set; }
        public string House { get; set; }

        /// <summary>"5.2", or null when ztoe gives the house no queue (see <see cref="StatusText"/>).</summary>
        public string Queue { get; set; }
        /// <summary>The ztoe text for a house without a queue ("В цей час не вимикається…").</summary>
        public string StatusText { get; set; }
        /// <summary>Consumer types of the chosen variant when ztoe lists the house more than once.</summary>
        public List<string> Consumers { get; private set; }

        /// <summary>Warnings before scheduled outages.</summary>
        public bool Planned { get; set; }
        /// <summary>Notifications about emergencies (addresses only).</summary>
        public bool Emergency { get; set; }

        /// <summary>PowerOn ids found for the address (cached, looked up again after 7 days).</summary>
        public List<long> PowerOnCityIds { get; private set; }
        public List<long> PowerOnStreetIds { get; private set; }
        public DateTime? PowerOnResolvedUtc { get; set; }
        /// <summary>When the queue was last checked on ztoe.</summary>
        public DateTime? CheckedUtc { get; set; }

        /// <summary>
        /// Not saved: set by Preferences when the user picked this address (or its queue) again, so Save keeps the
        /// new queue instead of the one a background check found meanwhile.
        /// </summary>
        public bool Edited;

        public bool HasAddress
        {
            get
            {
                return RemId > 0 && SettlementId > 0 && StreetIds.Count > 0 && !string.IsNullOrEmpty(House) && House.Trim().Length > 0;
            }
        }

        /// <summary>
        /// Identity of the place for duplicates and per-address state: "settlement|StreetKey|HouseKey" for an address,
        /// "q:5.2" for a queue only.
        /// </summary>
        public string Key
        {
            get
            {
                if (!HasAddress) return "q:" + (Queue ?? "");
                var street = !string.IsNullOrEmpty(StreetName) ? StreetKey.Of(StreetName) : StreetIds[0].ToString(CultureInfo.InvariantCulture);
                return SettlementId.ToString(CultureInfo.InvariantCulture) + "|" + street + "|" + HouseKey.Of(House);
            }
        }

        /// <summary>The name shown on tabs and in notifications.</summary>
        public string DisplayLabel(Strings s)
        {
            if (!string.IsNullOrEmpty(Label)) return Label;
            return DefaultLabel(s);
        }

        /// <summary>"Київська 77" (street without its type word, then the house), "буд. 77", or "Черга 5.2".</summary>
        public string DefaultLabel(Strings s)
        {
            if (HasAddress)
            {
                var street = CollapseSpaces(TextNorm.DecodeEntities(StreetName ?? ""));
                if (street.Length == 0) return s.HouseShort + " " + House.Trim();
                var tokens = new List<string>(street.Split(' '));
                if (tokens.Count > 1 && StreetKey.IsTypeWord(tokens[0])) tokens.RemoveAt(0);
                return string.Join(" ", tokens.ToArray()) + " " + House.Trim();
            }
            return string.Format(s.QueueBadge, Queue ?? "");
        }

        /// <summary>"м. Житомир, вул. Київська, 77", or "" for a queue only.</summary>
        public string AddressLine(Strings s)
        {
            if (!HasAddress) return "";
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(SettlementName)) parts.Add(SettlementName);
            if (!string.IsNullOrEmpty(StreetName)) parts.Add(StreetName);
            parts.Add(House.Trim());
            return string.Join(", ", parts.ToArray());
        }

        public SavedAddress Clone()
        {
            var c = (SavedAddress)MemberwiseClone();
            c.StreetIds = new List<int>(StreetIds);
            c.Consumers = new List<string>(Consumers);
            c.PowerOnCityIds = new List<long>(PowerOnCityIds);
            c.PowerOnStreetIds = new List<long>(PowerOnStreetIds);
            return c;
        }

        /// <summary>Whitespace collapsed, cut to 40 UTF-16 units without splitting a surrogate pair. Empty = automatic.</summary>
        public static string CleanLabel(string raw)
        {
            var s = CollapseSpaces(raw ?? "");
            if (s.Length > MaxLabelLength)
            {
                int cut = MaxLabelLength;
                if (char.IsHighSurrogate(s[cut - 1])) cut--;
                s = s.Substring(0, cut).TrimEnd();
            }
            return s;
        }

        private static string CollapseSpaces(string s)
        {
            var sb = new StringBuilder(s.Length);
            bool space = false;
            foreach (var ch in s)
            {
                if (ch == ' ' || ch == '\t' || ch == '\n' || ch == '\v' || ch == '\f' || ch == '\r' || ch == ' ' || ch == '​')
                {
                    space = true;
                    continue;
                }
                if (space && sb.Length > 0) sb.Append(' ');
                space = false;
                sb.Append(ch);
            }
            return sb.ToString();
        }

        public static bool IsValidId(string id)
        {
            return id != null && IdPattern.IsMatch(id);
        }

        public static string NewId()
        {
            const string chars = "abcdefghijklmnopqrstuvwxyz0123456789";
            var sb = new StringBuilder(8);
            lock (IdRandom)
            {
                for (int i = 0; i < 8; i++) sb.Append(chars[IdRandom.Next(chars.Length)]);
            }
            return sb.ToString();
        }
    }

    /// <summary>The saved addresses in the user's order (the first one is the main one).</summary>
    public sealed class AddressBook
    {
        public const int MaxItems = 5;
        public const int SchemaVersion = 1;

        private readonly List<SavedAddress> items = new List<SavedAddress>();

        public IList<SavedAddress> Items
        {
            get { return items.AsReadOnly(); }
        }

        public int Count
        {
            get { return items.Count; }
        }

        /// <summary>The first address (tray icon and tooltip), or null.</summary>
        public SavedAddress Main
        {
            get { return items.Count > 0 ? items[0] : null; }
        }

        public SavedAddress Find(string id)
        {
            foreach (var a in items)
            {
                if (a.Id == id) return a;
            }
            return null;
        }

        public int IndexOf(string id)
        {
            return items.FindIndex(delegate(SavedAddress a) { return a.Id == id; });
        }

        public AddressBook Clone()
        {
            var b = new AddressBook();
            foreach (var a in items) b.items.Add(a.Clone());
            return b;
        }

        /// <summary>The address saved with the same place (or the same queue), other than <paramref name="exceptId"/>.</summary>
        public SavedAddress FindDuplicate(SavedAddress candidate, string exceptId)
        {
            var key = candidate.Key;
            foreach (var a in items)
            {
                if (a.Id != exceptId && a.Key == key) return a;
            }
            return null;
        }

        /// <summary>Adds at the end; false when the book is full, the entry is empty or it repeats a saved place.</summary>
        public bool Add(SavedAddress a)
        {
            if (a == null || items.Count >= MaxItems || !IsUsable(a) || FindDuplicate(a, null) != null || Find(a.Id) != null) return false;
            a.Label = SavedAddress.CleanLabel(a.Label);
            items.Add(a);
            return true;
        }

        /// <summary>Replaces the entry with the same id (an edit keeps its place in the list).</summary>
        public bool Replace(SavedAddress a)
        {
            int i = IndexOf(a.Id);
            if (i < 0 || !IsUsable(a) || FindDuplicate(a, a.Id) != null) return false;
            a.Label = SavedAddress.CleanLabel(a.Label);
            items[i] = a;
            return true;
        }

        public bool Remove(string id)
        {
            int i = IndexOf(id);
            if (i < 0) return false;
            items.RemoveAt(i);
            return true;
        }

        /// <summary>Moves the entry to <paramref name="index"/> (clamped); the others shift.</summary>
        public bool Move(string id, int index)
        {
            int i = IndexOf(id);
            if (i < 0) return false;
            var a = items[i];
            items.RemoveAt(i);
            items.Insert(Math.Max(0, Math.Min(items.Count, index)), a);
            return true;
        }

        /// <summary>Distinct queues of the entries, in list order.</summary>
        public List<string> Queues()
        {
            var list = new List<string>();
            foreach (var a in items)
            {
                if (!string.IsNullOrEmpty(a.Queue) && !list.Contains(a.Queue)) list.Add(a.Queue);
            }
            return list;
        }

        private static bool IsUsable(SavedAddress a)
        {
            return SavedAddress.IsValidId(a.Id) && (a.HasAddress || ZtoeAddressParser.IsQueue(a.Queue) || IsQueueLike(a.Queue));
        }

        private static bool IsQueueLike(string q)
        {
            return AppSettings.IsQueueLabel(q);
        }

        /// <summary>The book for a user of an older version: one entry with the queue they had chosen.</summary>
        public static AddressBook Migrate(string queue)
        {
            var b = new AddressBook();
            if (AppSettings.IsQueueLabel(queue))
            {
                var a = new SavedAddress();
                a.Queue = queue.Trim();
                b.items.Add(a);
            }
            return b;
        }

        // ---- JSON -----------------------------------------------------------------------------

        public string ToJson()
        {
            var list = new List<object>();
            foreach (var a in items)
            {
                var o = new Dictionary<string, object>(StringComparer.Ordinal);
                o["id"] = a.Id;
                o["label"] = a.Label ?? "";
                if (a.HasAddress)
                {
                    var addr = new Dictionary<string, object>(StringComparer.Ordinal);
                    addr["remId"] = a.RemId;
                    addr["settlementId"] = a.SettlementId;
                    addr["settlementName"] = a.SettlementName ?? "";
                    addr["streetIds"] = a.StreetIds;
                    addr["streetName"] = a.StreetName ?? "";
                    addr["house"] = a.House;
                    o["address"] = addr;
                }
                o["queue"] = a.Queue;
                o["statusText"] = a.StatusText;
                o["consumers"] = a.Consumers;
                o["planned"] = a.Planned;
                o["emergency"] = a.Emergency;
                o["poweronCityIds"] = a.PowerOnCityIds;
                o["poweronStreetIds"] = a.PowerOnStreetIds;
                o["poweronResolved"] = Stamp(a.PowerOnResolvedUtc);
                o["checked"] = Stamp(a.CheckedUtc);
                list.Add(o);
            }
            var root = new Dictionary<string, object>(StringComparer.Ordinal);
            root["schemaVersion"] = SchemaVersion;
            root["items"] = list;
            return Json.Write(root);
        }

        /// <summary>
        /// The book from <see cref="ToJson"/>, repaired: entries without a valid id, without an address and a queue,
        /// repeated ids or places, and entries beyond 5 are dropped. Null when the text is not a book of this version.
        /// </summary>
        public static AddressBook FromJson(string json)
        {
            object root;
            if (string.IsNullOrEmpty(json) || !Json.TryParse(json, out root)) return null;
            var obj = Json.AsObject(root);
            if (obj == null || Json.GetLong(obj, "schemaVersion") != SchemaVersion) return null;
            var book = new AddressBook();
            var list = Json.AsArray(Json.Get(obj, "items"));
            if (list == null) return book;
            foreach (var item in list)
            {
                var o = Json.AsObject(item);
                if (o == null) continue;
                var a = new SavedAddress();
                a.Id = Json.GetString(o, "id");
                if (!SavedAddress.IsValidId(a.Id)) continue;
                a.Label = SavedAddress.CleanLabel(Json.GetString(o, "label"));
                var addr = Json.AsObject(Json.Get(o, "address"));
                if (addr != null)
                {
                    a.RemId = (int)(Json.GetLong(addr, "remId") ?? 0);
                    a.SettlementId = (int)(Json.GetLong(addr, "settlementId") ?? 0);
                    a.SettlementName = Json.GetString(addr, "settlementName") ?? "";
                    foreach (var id in Json.AsArray(Json.Get(addr, "streetIds")) ?? new List<object>())
                    {
                        var v = Json.ToLong(id);
                        if (v.HasValue && v.Value > 0 && v.Value <= int.MaxValue && !a.StreetIds.Contains((int)v.Value)) a.StreetIds.Add((int)v.Value);
                    }
                    a.StreetName = Json.GetString(addr, "streetName") ?? "";
                    a.House = Json.GetString(addr, "house") ?? "";
                    if (!a.HasAddress)
                    {
                        a.RemId = 0;
                        a.SettlementId = 0;
                        a.StreetIds.Clear();
                    }
                }
                var queue = Json.GetString(o, "queue");
                a.Queue = AppSettings.IsQueueLabel(queue) ? queue.Trim() : null;
                var status = Json.GetString(o, "statusText");
                a.StatusText = string.IsNullOrEmpty(status) || status.Trim().Length == 0 ? null : status;
                foreach (var c in Json.AsArray(Json.Get(o, "consumers")) ?? new List<object>())
                {
                    var t = ConsumerType.Of(c as string);
                    if (t.Length > 0 && !a.Consumers.Contains(t)) a.Consumers.Add(t);
                }
                a.Planned = Json.GetBool(o, "planned") ?? true;
                a.Emergency = Json.GetBool(o, "emergency") ?? true;
                ReadIds(Json.Get(o, "poweronCityIds"), a.PowerOnCityIds);
                ReadIds(Json.Get(o, "poweronStreetIds"), a.PowerOnStreetIds);
                a.PowerOnResolvedUtc = PowerOn.ParseStamp(Json.GetString(o, "poweronResolved"));
                a.CheckedUtc = PowerOn.ParseStamp(Json.GetString(o, "checked"));
                if (!a.HasAddress && a.Queue == null) continue;                 // empty
                if (book.Find(a.Id) != null || book.FindDuplicate(a, null) != null) continue;
                if (book.items.Count >= MaxItems) break;
                book.items.Add(a);
            }
            return book;
        }

        private static void ReadIds(object value, List<long> into)
        {
            foreach (var id in Json.AsArray(value) ?? new List<object>())
            {
                var v = Json.ToLong(id);
                if (v.HasValue && v.Value > 0 && !into.Contains(v.Value)) into.Add(v.Value);
            }
        }

        private static string Stamp(DateTime? t)
        {
            return t.HasValue ? PowerOn.Stamp(t.Value) : null;
        }
    }

    /// <summary>
    /// The address lists read from ztoe (settlements of a REM, streets of a settlement, houses of a street) with the
    /// time each was read, so the address picker opens without waiting. Kept in a file by the app.
    /// </summary>
    public sealed class AddressIndex
    {
        public const int Version = 1;
        public const int MaxHouseLists = 50;

        private sealed class Stamped<T>
        {
            public DateTime At;
            public T Value;
        }

        private readonly Dictionary<int, Stamped<List<ZtoeOption>>> settlements = new Dictionary<int, Stamped<List<ZtoeOption>>>();
        private readonly Dictionary<int, Stamped<List<ZtoeStreet>>> streets = new Dictionary<int, Stamped<List<ZtoeStreet>>>();
        private readonly Dictionary<string, Stamped<List<ZtoeHouse>>> houses = new Dictionary<string, Stamped<List<ZtoeHouse>>>(StringComparer.Ordinal);

        public static string HouseKeyFor(int settlementId, IList<int> streetIds)
        {
            return settlementId.ToString(CultureInfo.InvariantCulture) + "|" + (streetIds.Count > 0 ? streetIds[0] : 0).ToString(CultureInfo.InvariantCulture);
        }

        public List<ZtoeOption> Settlements(int remId, out DateTime at)
        {
            return Get(settlements, remId, out at);
        }

        public List<ZtoeStreet> Streets(int settlementId, out DateTime at)
        {
            return Get(streets, settlementId, out at);
        }

        public List<ZtoeHouse> Houses(int settlementId, IList<int> streetIds, out DateTime at)
        {
            return Get(houses, HouseKeyFor(settlementId, streetIds), out at);
        }

        public void PutSettlements(int remId, List<ZtoeOption> list, DateTime at)
        {
            Put(settlements, remId, list, at);
        }

        public void PutStreets(int settlementId, List<ZtoeStreet> list, DateTime at)
        {
            Put(streets, settlementId, list, at);
        }

        public void PutHouses(int settlementId, IList<int> streetIds, List<ZtoeHouse> list, DateTime at)
        {
            Put(houses, HouseKeyFor(settlementId, streetIds), list, at);
            if (houses.Count <= MaxHouseLists) return;
            // Drop the oldest house lists.
            var keys = new List<string>(houses.Keys);
            keys.Sort(delegate(string a, string b) { return houses[a].At.CompareTo(houses[b].At); });
            for (int i = 0; i < keys.Count - MaxHouseLists; i++) houses.Remove(keys[i]);
        }

        private static T Get<TKey, T>(Dictionary<TKey, Stamped<T>> map, TKey key, out DateTime at) where T : class
        {
            Stamped<T> s;
            if (map.TryGetValue(key, out s))
            {
                at = s.At;
                return s.Value;
            }
            at = DateTime.MinValue;
            return null;
        }

        private static void Put<TKey, T>(Dictionary<TKey, Stamped<T>> map, TKey key, T value, DateTime at)
        {
            var s = new Stamped<T>();
            s.At = at;
            s.Value = value;
            map[key] = s;
        }

        // ---- JSON -----------------------------------------------------------------------------

        public string ToJson()
        {
            var root = new Dictionary<string, object>(StringComparer.Ordinal);
            root["version"] = Version;

            var s = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var pair in settlements)
            {
                var items = new List<object>();
                foreach (var o in pair.Value.Value) items.Add(new List<object> { o.Id, o.Label });
                s[pair.Key.ToString(CultureInfo.InvariantCulture)] = Entry(pair.Value.At, items);
            }
            root["settlements"] = s;

            var st = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var pair in streets)
            {
                var items = new List<object>();
                foreach (var o in pair.Value.Value) items.Add(new List<object> { o.Name, o.Ids });
                st[pair.Key.ToString(CultureInfo.InvariantCulture)] = Entry(pair.Value.At, items);
            }
            root["streets"] = st;

            var h = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var pair in houses)
            {
                var items = new List<object>();
                foreach (var house in pair.Value.Value)
                {
                    var variants = new List<object>();
                    foreach (var v in house.Variants) variants.Add(new List<object> { v.Queue, v.StatusText, v.Consumers });
                    items.Add(new List<object> { house.Name, variants });
                }
                h[pair.Key] = Entry(pair.Value.At, items);
            }
            root["houses"] = h;
            return Json.Write(root);
        }

        private static Dictionary<string, object> Entry(DateTime at, List<object> items)
        {
            var e = new Dictionary<string, object>(StringComparer.Ordinal);
            e["at"] = PowerOn.Stamp(at);
            e["items"] = items;
            return e;
        }

        /// <summary>The index from <see cref="ToJson"/>; an empty index for broken text or another version.</summary>
        public static AddressIndex FromJson(string json)
        {
            var index = new AddressIndex();
            object root;
            if (string.IsNullOrEmpty(json) || !Json.TryParse(json, out root)) return index;
            var obj = Json.AsObject(root);
            if (obj == null || Json.GetLong(obj, "version") != Version) return index;
            try
            {
                foreach (var pair in Json.AsObject(Json.Get(obj, "settlements")) ?? new Dictionary<string, object>())
                {
                    int key;
                    DateTime at;
                    List<object> items;
                    if (!int.TryParse(pair.Key, NumberStyles.None, CultureInfo.InvariantCulture, out key) || !ReadEntry(pair.Value, out at, out items)) continue;
                    var list = new List<ZtoeOption>();
                    foreach (var item in items)
                    {
                        var a = Json.AsArray(item);
                        if (a == null || a.Count < 2) continue;
                        var id = Json.ToLong(a[0]);
                        var label = a[1] as string;
                        if (id.HasValue && id.Value > 0 && id.Value <= int.MaxValue && !string.IsNullOrEmpty(label)) list.Add(new ZtoeOption((int)id.Value, label));
                    }
                    if (list.Count > 0) index.PutSettlements(key, list, at);
                }
                foreach (var pair in Json.AsObject(Json.Get(obj, "streets")) ?? new Dictionary<string, object>())
                {
                    int key;
                    DateTime at;
                    List<object> items;
                    if (!int.TryParse(pair.Key, NumberStyles.None, CultureInfo.InvariantCulture, out key) || !ReadEntry(pair.Value, out at, out items)) continue;
                    var list = new List<ZtoeStreet>();
                    foreach (var item in items)
                    {
                        var a = Json.AsArray(item);
                        if (a == null || a.Count < 2) continue;
                        var name = a[0] as string;
                        var ids = new List<int>();
                        foreach (var id in Json.AsArray(a[1]) ?? new List<object>())
                        {
                            var v = Json.ToLong(id);
                            if (v.HasValue && v.Value > 0 && v.Value <= int.MaxValue) ids.Add((int)v.Value);
                        }
                        if (!string.IsNullOrEmpty(name) && ids.Count > 0) list.Add(new ZtoeStreet(name, ids));
                    }
                    if (list.Count > 0) index.PutStreets(key, list, at);
                }
                foreach (var pair in Json.AsObject(Json.Get(obj, "houses")) ?? new Dictionary<string, object>())
                {
                    DateTime at;
                    List<object> items;
                    if (!ReadEntry(pair.Value, out at, out items)) continue;
                    var list = new List<ZtoeHouse>();
                    foreach (var item in items)
                    {
                        var a = Json.AsArray(item);
                        if (a == null || a.Count < 2 || !(a[0] is string)) continue;
                        var variants = new List<HouseVariant>();
                        foreach (var v in Json.AsArray(a[1]) ?? new List<object>())
                        {
                            var va = Json.AsArray(v);
                            if (va == null || va.Count < 3) continue;
                            var consumers = new List<string>();
                            foreach (var c in Json.AsArray(va[2]) ?? new List<object>())
                            {
                                var t = ConsumerType.Of(c as string);
                                if (t.Length > 0) consumers.Add(t);
                            }
                            variants.Add(new HouseVariant(va[0] as string ?? "", va[1] as string, consumers));
                        }
                        if (variants.Count > 0) list.Add(new ZtoeHouse((string)a[0], variants));
                    }
                    if (list.Count > 0) index.houses[pair.Key] = new Stamped<List<ZtoeHouse>> { At = at, Value = list };
                }
            }
            catch (InvalidCastException)
            {
                return new AddressIndex();
            }
            return index;
        }

        private static bool ReadEntry(object value, out DateTime at, out List<object> items)
        {
            var o = Json.AsObject(value);
            var stamp = PowerOn.ParseStamp(Json.GetString(o, "at"));
            items = Json.AsArray(Json.Get(o, "items"));
            at = stamp ?? DateTime.MinValue;
            return stamp.HasValue && items != null;
        }
    }
}
