// UABlackoutPreWarning - warns before scheduled power outages (ZTOE schedule).
// Copyright (C) 2026 Igor Zakharov
// Licensed under the GNU General Public License v3.0 or later. See LICENSE.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UABlackoutPreWarning.Core;

namespace UABlackoutPreWarning
{
    /// <summary>
    /// Settlement, street and house lists from the ztoe address search, with a cache file
    /// (%LOCALAPPDATA%\UABlackoutPreWarning\address-index.json, next to the toast icon), so the address picker
    /// opens without waiting and works with the site down. Methods block: call them off the UI thread.
    /// </summary>
    internal static class AddressDirectory
    {
        public const string SiteUrl = "https://www.ztoe.com.ua/unhooking-search.php";
        private const int MaxPageBytes = 8 * 1024 * 1024;
        private static readonly TimeSpan ListAge = TimeSpan.FromDays(7);
        public static readonly TimeSpan HouseAge = TimeSpan.FromHours(6);

        private static readonly object Gate = new object();
        private static AddressIndex index;

        public static string CachePath
        {
            get
            {
                return Path.Combine(Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UABlackoutPreWarning"),
                    "address-index.json");
            }
        }

        private static AddressIndex Index
        {
            get
            {
                if (index == null)
                {
                    string json = null;
                    try
                    {
                        if (File.Exists(CachePath)) json = File.ReadAllText(CachePath, Encoding.UTF8);
                    }
                    catch (Exception)
                    {
                    }
                    index = AddressIndex.FromJson(json);
                }
                return index;
            }
        }

        /// <summary>Drops the in-memory copy (it is read again from the file on next use); for the memory trim.</summary>
        public static void Forget()
        {
            lock (Gate) index = null;
        }

        /// <summary>Writes the index text taken under the lock together with the change it contains.</summary>
        private static void Save(string json)
        {
            try
            {
                var path = CachePath;
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                var temp = path + ".tmp";
                File.WriteAllText(temp, json, new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            catch (Exception)
            {
                // The cache is only a convenience; the lists are read from the site again next time.
            }
        }

        private static string Page(string form)
        {
            string contentType;
            var bytes = Http.Post(SiteUrl, "text/html,*/*;q=0.8", form, MaxPageBytes, out contentType);
            return PageDecoder.Decode(bytes, contentType);
        }

        private static string Num(int value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>The settlements of a REM; the cached list when it is younger than a week (or the site fails).</summary>
        public static List<ZtoeOption> Settlements(int remId, bool refresh)
        {
            DateTime at;
            List<ZtoeOption> cached;
            lock (Gate) cached = Index.Settlements(remId, out at);
            if (cached != null && !refresh && DateTime.UtcNow - at < ListAge) return cached;
            try
            {
                var list = ZtoeAddressParser.ParseOptions(Page("rem_id=" + Num(remId)), "naspunkt_id");
                if (list.Count == 0) throw new InvalidDataException("No settlements on the page.");
                string json;
                lock (Gate)
                {
                    Index.PutSettlements(remId, list, DateTime.UtcNow);
                    json = Index.ToJson();
                }
                Save(json);
                return list;
            }
            catch (Exception)
            {
                if (cached != null) return cached;
                throw;
            }
        }

        /// <summary>The streets of a settlement, duplicate spellings merged.</summary>
        public static List<ZtoeStreet> Streets(int remId, int settlementId, bool refresh)
        {
            DateTime at;
            List<ZtoeStreet> cached;
            lock (Gate) cached = Index.Streets(settlementId, out at);
            if (cached != null && !refresh && DateTime.UtcNow - at < ListAge) return cached;
            try
            {
                var options = ZtoeAddressParser.ParseOptions(Page("rem_id=" + Num(remId) + "&naspunkt_id=" + Num(settlementId)), "vulica_id");
                var list = ZtoeAddressParser.MergeStreets(options);
                if (list.Count == 0) throw new InvalidDataException("No streets on the page.");
                string json;
                lock (Gate)
                {
                    Index.PutStreets(settlementId, list, DateTime.UtcNow);
                    json = Index.ToJson();
                }
                Save(json);
                return list;
            }
            catch (Exception)
            {
                if (cached != null) return cached;
                throw;
            }
        }

        /// <summary>
        /// The houses of a street with their queues: one request per spelling of the street (all records, all=1),
        /// united. The cached list is used while younger than <paramref name="maxAge"/>, or when the site fails.
        /// </summary>
        public static List<ZtoeHouse> Houses(int remId, int settlementId, string streetName, IList<int> streetIds, TimeSpan maxAge)
        {
            DateTime at;
            List<ZtoeHouse> cached;
            lock (Gate) cached = Index.Houses(settlementId, streetIds, out at);
            if (cached != null && DateTime.UtcNow - at < maxAge) return cached;
            try
            {
                var rows = new List<ZtoeAddressParser.HouseRow>();
                foreach (var id in streetIds)
                {
                    var html = Page("rem_id=" + Num(remId) + "&naspunkt_id=" + Num(settlementId) + "&vulica_id=" + Num(id) + "&all=1");
                    var all = ZtoeAddressParser.ParseRows(html);
                    var key = StreetKey.Of(streetName ?? "");
                    var mine = all.FindAll(delegate(ZtoeAddressParser.HouseRow r) { return StreetKey.Of(r.Street) == key; });
                    rows.AddRange(mine.Count > 0 ? mine : all);
                }
                var list = ZtoeAddressParser.BuildHouses(rows);
                if (list.Count == 0) throw new InvalidDataException("No houses on the page.");
                string json;
                lock (Gate)
                {
                    Index.PutHouses(settlementId, streetIds, list, DateTime.UtcNow);
                    json = Index.ToJson();
                }
                Save(json);
                return list;
            }
            catch (Exception)
            {
                if (cached != null) return cached;
                throw;
            }
        }
    }

    /// <summary>What one PowerOn check found for an address.</summary>
    internal sealed class PowerOnResult
    {
        public string AddressId;
        public string AddressKey;
        /// <summary>Ids looked up again (null: unchanged).</summary>
        public List<long> CityIds, StreetIds;
        public bool Resolved;
        /// <summary>The address is not on PowerOn: no emergency data for it.</summary>
        public bool Unresolved;
        /// <summary>Null when the request failed (never "no emergency").</summary>
        public List<EmergencyRecord> Records;
        /// <summary>Null when the request failed (keep the last list).</summary>
        public List<RepairWork> Repairs;
        public string Error;
        /// <summary>The ztoe re-check: new queue variant (null: not checked or the house was not found).</summary>
        public HouseVariant Variant;
        public bool Checked;
        /// <summary>The address's CheckedUtc when the check started (a different value later = picked again meanwhile).</summary>
        public DateTime? CheckedBefore;
    }

    /// <summary>
    /// Asks PowerOn about saved addresses (emergencies and repair works) and re-checks each address's queue on ztoe
    /// every 6 hours. Blocking; runs on a background thread with copies of the addresses.
    /// </summary>
    internal static class AddressChecker
    {
        private const int MaxJsonBytes = 4 * 1024 * 1024;
        private static readonly TimeSpan IdsAge = TimeSpan.FromDays(7);

        public static List<PowerOnResult> Run(IList<SavedAddress> addresses, DateTime today)
        {
            var results = new List<PowerOnResult>();
            foreach (var a in addresses)
            {
                if (!a.HasAddress) continue;
                results.Add(Check(a, today));
            }
            return results;
        }

        private static string GetJson(string url)
        {
            string contentType;
            return Encoding.UTF8.GetString(Http.Get(url, PowerOn.Accept, MaxJsonBytes, out contentType));
        }

        private static PowerOnResult Check(SavedAddress a, DateTime today)
        {
            var r = new PowerOnResult();
            r.AddressId = a.Id;
            r.AddressKey = a.Key;
            r.CheckedBefore = a.CheckedUtc;
            var streetIds = a.PowerOnStreetIds;
            try
            {
                bool stale = !a.PowerOnResolvedUtc.HasValue || DateTime.UtcNow - a.PowerOnResolvedUtc.Value > IdsAge;
                if (streetIds.Count == 0 || stale)
                {
                    List<long> cityIds;
                    streetIds = Resolve(a, out cityIds);
                    r.CityIds = cityIds;
                    r.StreetIds = streetIds;
                    r.Resolved = true;
                }
                if (streetIds.Count == 0)
                {
                    r.Unresolved = true;
                }
                else
                {
                    var limit = today.Date.AddDays(2);
                    var rows = PowerOn.ParseRows(GetJson(PowerOn.AccidentsUrl(streetIds)));
                    r.Records = PowerOn.EmergencyRecordsFor(rows, a.House)
                        .FindAll(delegate(EmergencyRecord e) { return e.Start < limit; });  // rows dated days ahead
                    try
                    {
                        r.Repairs = PowerOn.RepairWorksFor(PowerOn.ParseRows(GetJson(PowerOn.RepairsUrl(streetIds, today))), a.House, today);
                    }
                    catch (Exception)
                    {
                        r.Repairs = null;
                    }
                }
            }
            catch (Exception ex)
            {
                r.Records = null;
                r.Error = ScheduleFetcher.Describe(ex);
            }

            // The queue of the house on ztoe, every 6 hours; a failure keeps what is saved.
            if (!a.CheckedUtc.HasValue || DateTime.UtcNow - a.CheckedUtc.Value > AddressDirectory.HouseAge)
            {
                try
                {
                    var houses = AddressDirectory.Houses(a.RemId, a.SettlementId, a.StreetName, a.StreetIds, AddressDirectory.HouseAge);
                    var house = ZtoeAddressParser.FindHouse(houses, a.House);
                    if (house != null)
                    {
                        r.Variant = HouseVariants.Pick(house.Variants, a.Queue ?? "", a.Consumers);
                    }
                    r.Checked = true;
                }
                catch (Exception)
                {
                }
            }
            return r;
        }

        /// <summary>PowerOn city ids by the settlement's name (inside the REM first), then street ids by street key.</summary>
        private static List<long> Resolve(SavedAddress a, out List<long> cityIds)
        {
            var rem = Rems.ByZtoeId(a.RemId);
            var bare = ZtoeAddressParser.BareCityName(a.SettlementName);
            var wanted = ZtoeAddressParser.CityKey(a.SettlementName);
            cityIds = new List<long>();
            foreach (var otg in new[] { rem != null ? rem.PowerOnOtgId : 0, 0 })
            {
                foreach (var c in PowerOn.ParseNames(GetJson(PowerOn.CitiesUrl(bare, otg))))
                {
                    if (ZtoeAddressParser.CityKey(c.Name) == wanted && !cityIds.Contains(c.Id)) cityIds.Add(c.Id);
                }
                if (cityIds.Count > 0 || otg == 0) break;
            }
            var streetIds = new List<long>();
            if (cityIds.Count == 0) return streetIds;
            var key = StreetKey.Of(a.StreetName ?? "");
            foreach (var s in PowerOn.ParseNames(GetJson(PowerOn.StreetsUrl(cityIds))))
            {
                if (StreetKey.Of(s.Name) == key && !streetIds.Contains(s.Id)) streetIds.Add(s.Id);
            }
            return streetIds;
        }
    }
}
