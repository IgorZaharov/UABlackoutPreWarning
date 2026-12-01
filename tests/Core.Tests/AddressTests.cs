// UABlackoutPreWarning - core logic tests: addresses, PowerOn emergencies, JSON.
// Copyright (C) 2026 Igor Zakharov
// Licensed under the GNU General Public License v3.0 or later. See LICENSE.
//
// tests/Fixtures/vectors/*.json are the golden cases of the Android app (spec/vectors of
// IgorZaharov/Android-ZTBlackoutPreWarning); both apps must give the same answers.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UABlackoutPreWarning.Core;

namespace UABlackoutPreWarning.Tests
{
    internal static partial class Program
    {
        private static void RunAddressTests()
        {
            Run("JSON: values, escapes, round trip", JsonBasics);
            Run("JSON: invalid text is rejected", JsonInvalid);
            Run("Vectors: street and house keys", VectorAddressKeys);
            Run("Vectors: house variants and picks", VectorHouseVariants);
            Run("Vectors: PowerOn timestamps", VectorTimestamps);
            Run("Vectors: PowerOn emergency mapping", VectorEmergencyMapping);
            Run("Vectors: PowerOn repair mapping", VectorRepairMapping);
            Run("Vectors: emergency ledger", VectorEmergencyLedger);
            Run("PowerOn: both answer shapes, broken answer fails", PowerOnShapes);
            Run("Fixture: PowerOn accidents of 01.12", FixturePowerOn);
            Run("Fixture: ztoe address page selects", FixtureAddressSelects);
            Run("Fixture: ztoe address page houses and variants", FixtureAddressHouses);
            Run("Address: settlement names for PowerOn", SettlementNames);
            Run("Address book: migration from a queue", BookMigration);
            Run("Address book: add, duplicates, limit, move", BookOperations);
            Run("Address book: JSON round trip and repair", BookJson);
            Run("Address book: labels", BookLabels);
            Run("Address index: JSON round trip", IndexJson);
            Run("Planner: queues are warned separately, old keys still count", PlannerScopes);
            Run("Strip: emergency and repair cells", ExtraCells);
            Run("Next blackout: emergency in progress", NextEmergency);
            Run("Emergency: one continuous outage is announced once", EmergencyDeliveryRules);
            Run("Emergency: ledger JSON round trip", LedgerJson);
            Run("Strings: emergency notifications", EmergencyTexts);
        }

        private static object LoadVector(string name)
        {
            return Json.Parse(File.ReadAllText(Path.Combine(Path.Combine(fixtures, "vectors"), name), Encoding.UTF8));
        }

        private static Dictionary<string, object> O(object v)
        {
            return Json.AsObject(v);
        }

        private static List<object> A(object v)
        {
            return Json.AsArray(v);
        }

        private static DateTime? Stamp(object v)
        {
            return PowerOn.ParseStamp(v as string);
        }

        // ---- JSON -------------------------------------------------------------------------

        private static void JsonBasics()
        {
            var v = O(Json.Parse("{\"a\":1,\"b\":-2.5e1,\"c\":\"\\u0416\\/x\\n\\\"\",\"d\":[true,false,null],\"e\":{}}"));
            Equal(1L, Json.Get(v, "a"), "long");
            Equal(-25.0, Json.Get(v, "b"), "double");
            Equal("Ж/x\n\"", Json.Get(v, "c"), "escapes");
            Equal(3, A(Json.Get(v, "d")).Count, "array");
            Equal(true, A(Json.Get(v, "d"))[0], "true");
            True(A(Json.Get(v, "d"))[2] == null, "null");
            Equal("\U0001F600", Json.Parse("\"\\ud83d\\ude00\""), "surrogate pair");
            var text = Json.Write(v);
            Equal(text, Json.Write(Json.Parse(text)), "round trip");
            Equal("{\"k\":\"a\\\"b\\\\c\\u0001\"}", Json.Write(new Dictionary<string, object> { { "k", "a\"b\\c\u0001" } }), "writer escapes");
            Equal("123", Json.GetString(O(Json.Parse("{\"n\":123}")), "n"), "number as string");
        }

        private static void JsonInvalid()
        {
            foreach (var bad in new[] { "", "{", "[1,]", "{\"a\" 1}", "\"open", "tru", "{} x", "[01x]", "{'a':1}" })
            {
                object ignored;
                True(!Json.TryParse(bad, out ignored), "rejects " + bad);
            }
        }

        // ---- vectors ----------------------------------------------------------------------

        private static void VectorAddressKeys()
        {
            var v = O(LoadVector("address_keys.json"));
            foreach (var group in A(v["streetEqual"]))
            {
                var names = A(group);
                var key = StreetKey.Of((string)names[0]);
                foreach (var n in names) Equal(key, StreetKey.Of((string)n), "street key of " + n);
            }
            foreach (var pair in A(v["streetDistinct"]))
            {
                var p = A(pair);
                True(StreetKey.Of((string)p[0]) != StreetKey.Of((string)p[1]), "streets differ: " + p[0] + " / " + p[1]);
            }
            foreach (var group in A(v["houseEqual"]))
            {
                var names = A(group);
                var key = HouseKey.Of((string)names[0]);
                foreach (var n in names) Equal(key, HouseKey.Of((string)n), "house key of " + n);
            }
            foreach (var pair in A(v["houseDistinct"]))
            {
                var p = A(pair);
                True(HouseKey.Of((string)p[0]) != HouseKey.Of((string)p[1]), "houses differ: " + p[0] + " / " + p[1]);
            }
            foreach (var c in A(v["listContains"]))
            {
                var o = O(c);
                Equal(o["expect"], HouseKey.ListContains((string)o["buildingNames"], (string)o["house"]),
                    "list " + o["buildingNames"] + " contains " + o["house"]);
            }
            Equal("'", TextNorm.DecodeEntities("&amp;#039;"), "double escaped apostrophe");
            Equal("a&b", TextNorm.DecodeEntities("a&amp;b"), "amp");
        }

        private static void VectorHouseVariants()
        {
            var v = O(LoadVector("house_variants.json"));
            foreach (var c in A(v["consumerType"]))
            {
                var p = A(c);
                Equal(p[1], ConsumerType.Of((string)p[0]), "consumer type of " + p[0]);
            }
            foreach (var c in A(v["merge"]))
            {
                var o = O(c);
                var variants = new List<HouseVariant>();
                foreach (var r in A(o["rows"]))
                {
                    var row = O(r);
                    variants = HouseVariants.Add(variants, (string)row["queue"], row["status"] as string, row["consumer"] as string);
                }
                var ordered = HouseVariants.Ordered(variants);
                var expect = A(o["expect"]);
                Equal(expect.Count, ordered.Count, o["name"] + ": variant count");
                for (int i = 0; i < expect.Count; i++)
                {
                    var e = O(expect[i]);
                    Equal(e["queue"], ordered[i].Queue, o["name"] + ": queue " + i);
                    Equal(e["status"], ordered[i].StatusText, o["name"] + ": status " + i);
                    Equal(JoinObjects(A(e["consumers"])), string.Join(",", new List<string>(ordered[i].Consumers).ToArray()), o["name"] + ": consumers " + i);
                }
                foreach (var pk in A(o["picks"]))
                {
                    var pick = O(pk);
                    var consumers = new List<string>();
                    foreach (var t in A(Json.Get(pick, "consumers")) ?? new List<object>()) consumers.Add((string)t);
                    var got = HouseVariants.Pick(variants, pick["preferred"] as string, consumers);
                    Equal(pick["queue"], got.Queue, o["name"] + ": pick for " + pick["preferred"]);
                    Equal(pick["status"], got.StatusText, o["name"] + ": pick status for " + pick["preferred"]);
                }
            }
        }

        private static string JoinObjects(List<object> list)
        {
            var parts = new List<string>();
            foreach (var x in list) parts.Add((string)x);
            return string.Join(",", parts.ToArray());
        }

        private static void VectorTimestamps()
        {
            foreach (var c in A(O(LoadVector("poweron_api.json"))["timestamps"]))
            {
                var o = O(c);
                var t = PowerOn.ParseTime((string)o["in"]);
                Equal(o["out"], t.HasValue ? PowerOn.Stamp(t.Value) : null, "time of " + o["in"]);
            }
        }

        private static List<PowerOnRow> Rows(object rows)
        {
            var list = new List<PowerOnRow>();
            foreach (var r in A(rows)) list.Add(PowerOn.RowFromMap(O(r)));
            return list;
        }

        private static void VectorEmergencyMapping()
        {
            foreach (var c in A(O(LoadVector("poweron_api.json"))["emergencyMapping"]))
            {
                var o = O(c);
                var got = PowerOn.EmergencyRecordsFor(Rows(o["rows"]), (string)o["house"]);
                var expect = A(o["expect"]);
                Equal(expect.Count, got.Count, o["name"] + ": count");
                for (int i = 0; i < expect.Count; i++)
                {
                    var e = O(expect[i]);
                    Equal(e["id"], got[i].Id, o["name"] + ": id");
                    Equal(Stamp(e["start"]), (DateTime?)got[i].Start, o["name"] + ": start");
                    Equal(Stamp(e["estimatedEnd"]), got[i].EstimatedEnd, o["name"] + ": estimate");
                    Equal(e["label"], got[i].Label, o["name"] + ": label");
                }
            }
        }

        private static void VectorRepairMapping()
        {
            foreach (var c in A(O(LoadVector("poweron_api.json"))["repairMapping"]))
            {
                var o = O(c);
                var today = DateTime.ParseExact((string)o["today"], "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
                var got = PowerOn.RepairWorksFor(Rows(o["rows"]), (string)o["house"], today);
                var expect = A(o["expect"]);
                Equal(expect.Count, got.Count, o["name"] + ": count");
                for (int i = 0; i < expect.Count; i++)
                {
                    var e = O(expect[i]);
                    Equal(e["id"], got[i].Id, o["name"] + ": id");
                    Equal(Stamp(e["start"]), (DateTime?)got[i].Start, o["name"] + ": start");
                    Equal(Stamp(e["end"]), (DateTime?)got[i].End, o["name"] + ": end");
                    Equal(e["label"], got[i].Label, o["name"] + ": label");
                }
            }
        }

        private static void VectorEmergencyLedger()
        {
            foreach (var c in A(O(LoadVector("emergency_ledger.json"))["cases"]))
            {
                var o = O(c);
                var key = (string)o["addressKey"];
                var entries = new List<LedgerEntry>();
                int step = 0;
                foreach (var s in A(o["steps"]))
                {
                    var st = O(s);
                    var now = Stamp(st["now"]).Value;
                    var fetch = O(st["fetch"]);
                    List<EmergencyRecord> records = null;
                    if (fetch.ContainsKey("confirmed"))
                    {
                        records = new List<EmergencyRecord>();
                        foreach (var r in A(fetch["confirmed"]))
                        {
                            var rec = O(r);
                            records.Add(new EmergencyRecord((string)rec["id"], Stamp(rec["start"]).Value,
                                Stamp(Json.Get(rec, "estimatedEnd")), Json.Get(rec, "label") as string));
                        }
                    }
                    List<EmergencyEvent> events;
                    entries = EmergencyLedger.Reconcile(entries, records, now, out events);
                    var expect = A(st["events"]);
                    var what = o["name"] + ", step " + step;
                    Equal(expect.Count, events.Count, what + ": event count");
                    for (int i = 0; i < expect.Count; i++)
                    {
                        var e = O(expect[i]);
                        var kind = (string)e["kind"];
                        Equal(kind, events[i].Kind == EmergencyEventKind.Start ? "START" : events[i].Kind == EmergencyEventKind.End ? "END" : "ETA_CHANGED", what + ": kind");
                        Equal(e["key"], events[i].Key(key), what + ": key");
                        if (e.ContainsKey("upcoming")) Equal(e["upcoming"], events[i].Upcoming, what + ": upcoming");
                        if (e.ContainsKey("earlyEnd")) Equal(e["earlyEnd"], events[i].EarlyEnd, what + ": early end");
                    }
                    // Persisting between steps must not change anything.
                    entries = EmergencyLedger.FromJson(Json.Parse(Json.Write(EmergencyLedger.ToJson(entries))));
                    step++;
                }
            }
        }

        // ---- PowerOn ----------------------------------------------------------------------

        private static void PowerOnShapes()
        {
            var row = "{\"id\":1,\"street\":{\"id\":5,\"name\":\"вул. Київська\"},\"dateEvent\":\"2026-12-01T09:00:00+00:00\"," +
                      "\"datePlanIn\":\"2026-12-01T17:00:00+00:00\",\"switchSubReason\":0,\"buildingNames\":\"1, 2\"}";
            Equal(1, PowerOn.ParseRows("{\"hydra:member\":[" + row + "],\"hydra:totalItems\":1}").Count, "ld+json collection");
            Equal(1, PowerOn.ParseRows("[" + row + "]").Count, "plain array");
            Equal(0, PowerOn.ParseRows("{\"hydra:member\":[]}").Count, "confirmed empty");
            foreach (var bad in new[] { "{\"error\":1}", "<html>", "[{\"id\":1", "" })
            {
                bool failedAsExpected = false;
                try
                {
                    PowerOn.ParseRows(bad);
                }
                catch (FormatException)
                {
                    failedAsExpected = true;
                }
                True(failedAsExpected, "broken answer fails: " + bad);
            }
            Equal("https://api-ztoe-poweron.inneti.net/api/pw_accidents?street.id%5B%5D=4757&street.id%5B%5D=9&switchSubReason%5B%5D=0" +
                  "&switchSubReason%5B%5D=1&switchSubReason%5B%5D=3&pagination=false", PowerOn.AccidentsUrl(new long[] { 4757, 9 }), "accidents URL");
        }

        private static void FixturePowerOn()
        {
            var rows = PowerOn.ParseRows(File.ReadAllText(Path.Combine(fixtures, "poweron-accidents-2026-12-01.json"), Encoding.UTF8));
            Equal(7, rows.Count, "rows");
            var myru = rows.FindAll(delegate(PowerOnRow r) { return r.StreetId == 4781; });
            Equal(1, myru.Count, "проспект Миру row");
            var records = PowerOn.EmergencyRecordsFor(myru, "23-А");
            Equal(1, records.Count, "emergency for 23-А");
            Equal("pw_2026-12-01T09:00", records[0].Id, "id");
            Equal((DateTime?)new DateTime(2026, 12, 1, 17, 0, 0), records[0].EstimatedEnd, "estimate (offset ignored)");
            Equal(0, PowerOn.EmergencyRecordsFor(myru, "2").Count, "house 2 not listed");
        }

        // ---- ztoe address page ---------------------------------------------------------------

        private static string AddressPage()
        {
            return PageDecoder.Decode(File.ReadAllBytes(Path.Combine(fixtures, "ztoe-address-2026-12-01.html")), null);
        }

        private static void FixtureAddressSelects()
        {
            var html = AddressPage();
            var rems = ZtoeAddressParser.ParseOptions(html, "rem_id");
            Equal(19, rems.Count, "REMs");
            foreach (var r in rems) True(Rems.ByZtoeId(r.Id) != null, "REM " + r.Id + " is in the table");
            var settlements = ZtoeAddressParser.ParseOptions(html, "naspunkt_id");
            True(settlements.Count > 50, "settlements of the Zhytomyr REM");
            var city = settlements.Find(delegate(ZtoeOption o) { return o.Id == 18730; });
            Equal("місто Житомир", city.Label, "Zhytomyr city label");
            Equal("м. Житомир", ZtoeAddressParser.FormatSettlement(city.Label), "formatted");
            var options = ZtoeAddressParser.ParseOptions(html, "vulica_id");
            var streets = ZtoeAddressParser.MergeStreets(options);
            True(options.Count > 900, "street options");
            True(streets.Count < options.Count, "duplicate spellings merged");
            var myru = streets.Find(delegate(ZtoeStreet s) { return s.Ids.Contains(199313); });
            Equal("проспект Миру", myru.Name, "street name");
            foreach (var s in streets) Equal(s.Name, s.Name.Trim(), "names trimmed");
        }

        private static void FixtureAddressHouses()
        {
            var houses = ZtoeAddressParser.ParseHouses(AddressPage(), "проспект Миру");
            True(houses.Count > 20, "houses of проспект Миру");
            var h1 = ZtoeAddressParser.FindHouse(houses, "1");
            True(h1 != null, "house 1");
            Equal("4.1", h1.Variants[0].Queue, "house 1 queue");
            True(h1.Variants[0].HasConsumer(ConsumerType.Household), "households first");
            Equal(houses[0].Name, ZtoeAddressParser.FindHouse(houses, houses[0].Name).Name, "find by name");
            int previous = -1;
            foreach (var h in houses)
            {
                int n;
                var digits = System.Text.RegularExpressions.Regex.Match(h.Name, @"^\d+").Value;
                if (!int.TryParse(digits, out n)) continue;
                True(n >= previous, "sorted by number: " + h.Name);
                previous = n;
            }
            Equal(houses.Count, ZtoeAddressParser.ParseHouses(AddressPage(), "просп. Миру").Count, "other spelling of the street type");
        }

        private static void SettlementNames()
        {
            Equal("Житомир", ZtoeAddressParser.BareCityName("м. Житомир"), "town");
            Equal("Житомир", ZtoeAddressParser.BareCityName("місто Житомир"), "місто");
            Equal("Барашівка", ZtoeAddressParser.BareCityName("с. Барашівка"), "village");
            Equal("Миропіль", ZtoeAddressParser.BareCityName("селище Миропіль"), "селище");
            Equal(ZtoeAddressParser.CityKey("м. Житомир"), ZtoeAddressParser.CityKey("Житомир"), "city key");
        }

        // ---- address book ----------------------------------------------------------------------

        private static SavedAddress MyruAddress()
        {
            var a = new SavedAddress();
            a.RemId = 7;
            a.SettlementId = 18730;
            a.SettlementName = "м. Житомир";
            a.StreetIds.Add(199313);
            a.StreetName = "проспект Миру";
            a.House = "23";
            a.Queue = "5.2";
            return a;
        }

        private static void BookMigration()
        {
            var b = AddressBook.Migrate("4.1");
            Equal(1, b.Count, "one entry");
            Equal("4.1", b.Main.Queue, "queue");
            True(!b.Main.HasAddress, "queue only");
            True(b.Main.Planned && b.Main.Emergency, "switches on");
            Equal(0, AddressBook.Migrate("").Count, "nothing to migrate");

            var settings = new AppSettings();
            settings.Queue = "3.2";
            settings.Normalize();
            Equal("3.2", settings.Addresses.Main.Queue, "settings migrate their queue");
            settings.Addresses.Move(settings.Addresses.Main.Id, 0);
            var other = new SavedAddress();
            other.Queue = "1.1";
            settings.Addresses.Add(other);
            settings.Addresses.Move(other.Id, 0);
            settings.Normalize();
            Equal("1.1", settings.Queue, "Queue mirrors the first entry");
            var copy = settings.Clone();
            copy.Addresses.Remove(other.Id);
            Equal(2, settings.Addresses.Count, "clone is deep");
        }

        private static void BookOperations()
        {
            var b = new AddressBook();
            True(b.Add(MyruAddress()), "add address");
            True(!b.Add(MyruAddress()), "same place refused");
            var other = MyruAddress();
            other.House = "23-А";
            True(b.Add(other), "other house");
            var spelled = MyruAddress();
            spelled.House = "23а";
            True(b.FindDuplicate(spelled, null) == other, "23а is the same house as 23-А");
            var q = new SavedAddress();
            q.Queue = "5.2";
            True(b.Add(q), "queue only next to an address with the same queue");
            var q2 = new SavedAddress();
            q2.Queue = "5.2";
            True(!b.Add(q2), "same queue twice refused");
            for (int i = 1; i <= 2; i++)
            {
                var x = new SavedAddress();
                x.Queue = i + ".1";
                True(b.Add(x), "add " + i);
            }
            Equal(AddressBook.MaxItems, b.Count, "full");
            var extra = new SavedAddress();
            extra.Queue = "6.1";
            True(!b.Add(extra), "limit");
            var empty = new SavedAddress();
            True(!b.Add(empty), "empty entry refused");
            True(b.Move(q.Id, 0), "move");
            Equal(q.Id, b.Main.Id, "moved first");
            True(b.Remove(q.Id), "remove");
            Equal(4, b.Count, "removed");
            Equal("5.2,1.1,2.1", string.Join(",", b.Queues().ToArray()), "distinct queues");
            var edited = b.Items[1].Clone();
            edited.House = "23";
            True(!b.Replace(edited), "edit onto another saved place refused");
            edited.House = "25";
            True(b.Replace(edited), "edit keeps its place");
            Equal("25", b.Items[1].House, "edited");
        }

        private static void BookJson()
        {
            var b = new AddressBook();
            var a = MyruAddress();
            a.Label = "  Дім   мами ";
            a.Consumers.Add(ConsumerType.Household);
            a.Emergency = false;
            a.PowerOnCityIds.Add(333);
            a.PowerOnStreetIds.Add(4781);
            a.PowerOnResolvedUtc = new DateTime(2026, 12, 1, 10, 0, 0);
            b.Add(a);
            var q = new SavedAddress();
            q.Queue = "1.2";
            q.Planned = false;
            b.Add(q);
            var copy = AddressBook.FromJson(b.ToJson());
            Equal(b.ToJson(), copy.ToJson(), "round trip");
            Equal("Дім мами", copy.Main.Label, "label cleaned");
            Equal(false, copy.Main.Emergency, "switch kept");
            Equal(a.Key, copy.Main.Key, "key");
            Equal(4781L, copy.Main.PowerOnStreetIds[0], "PowerOn ids kept");
            True(AddressBook.FromJson("{\"schemaVersion\":2,\"items\":[]}") == null, "other version");
            True(AddressBook.FromJson("not json") == null, "broken text");
            var repaired = AddressBook.FromJson("{\"schemaVersion\":1,\"items\":[{\"id\":\"BAD!\",\"queue\":\"1.1\"}," +
                "{\"id\":\"abcd1234\",\"queue\":\"9.9.9\"},{\"id\":\"abcd1235\",\"queue\":\"2.2\"},{\"id\":\"abcd1235\",\"queue\":\"3.2\"}," +
                "{\"id\":\"abcd1236\",\"queue\":\"2.2\"},{\"id\":\"abcd1237\",\"queue\":\"3.1\",\"planned\":\"yes\"}]}");
            Equal(2, repaired.Count, "invalid, empty and repeated entries dropped");
            Equal(true, repaired.Items[1].Planned, "a switch of the wrong type reads as on");
        }

        private static void BookLabels()
        {
            var uk = Strings.Ukrainian();
            var a = MyruAddress();
            a.StreetName = "вул. Київська";
            a.House = "77";
            Equal("Київська 77", a.DisplayLabel(uk), "street without its type word");
            a.StreetName = "";
            Equal("буд. 77", a.DisplayLabel(uk), "no street name");
            a.Label = "Робота";
            Equal("Робота", a.DisplayLabel(uk), "own name");
            var q = new SavedAddress();
            q.Queue = "5.1";
            Equal("Черга 5.1", q.DisplayLabel(uk), "queue only");
            Equal("Queue 5.1", q.DisplayLabel(Strings.English()), "queue only, English");
            Equal("м. Житомир, проспект Миру, 23", MyruAddress().AddressLine(uk), "address line");
            Equal(SavedAddress.MaxLabelLength, SavedAddress.CleanLabel(new string('x', 60)).Length, "label cut");
            Equal("", SavedAddress.CleanLabel(" \t "), "blank label is automatic");
        }

        private static void IndexJson()
        {
            var index = new AddressIndex();
            var at = new DateTime(2026, 12, 1, 13, 20, 0);
            index.PutSettlements(7, new List<ZtoeOption> { new ZtoeOption(18730, "місто Житомир") }, at);
            index.PutStreets(18730, new List<ZtoeStreet> { new ZtoeStreet("вул. В'ячеслава Липинського", new[] { 176316, 174295 }) }, at);
            var variants = HouseVariants.Add(new List<HouseVariant>(), "5.2", null, "побутові споживачі");
            variants = HouseVariants.Add(variants, "1.2", null, "непобутові (юридичні) споживачі");
            index.PutHouses(18730, new[] { 176316, 174295 }, new List<ZtoeHouse> { new ZtoeHouse("23", variants) }, at);
            var copy = AddressIndex.FromJson(index.ToJson());
            Equal(index.ToJson(), copy.ToJson(), "round trip");
            DateTime got;
            Equal(2, copy.Streets(18730, out got)[0].Ids.Count, "merged street ids kept");
            Equal(at, got, "time kept");
            Equal(2, copy.Houses(18730, new[] { 176316 }, out got)[0].Variants.Count, "variants kept");
            True(copy.Houses(18730, new[] { 1 }, out got) == null, "other street not cached");
            Equal(0, AddressIndex.FromJson("{\"version\":99}").ToJson().Length - "{\"version\":1,\"settlements\":{},\"streets\":{},\"houses\":{}}".Length, "other version is empty");
        }

        // ---- warnings and the main window -------------------------------------------------------

        private static void PlannerScopes()
        {
            var p = new WarningPlanner();
            var s = new[] { new BlackoutSeries(T("14:00"), T("16:00")) };
            Equal(1, p.Due(s, T("13:55"), 10, "q5.2").Count, "queue 5.2 warned");
            Equal(0, p.Due(s, T("13:56"), 10, "q5.2").Count, "once");
            Equal(1, p.Due(s, T("13:56"), 10, "q4.1").Count, "queue 4.1 at the same time is its own warning");
            var old = new WarningPlanner();
            old.Load("2026-10-28T14:00");
            Equal(0, old.Due(s, T("13:55"), 10, "q5.2").Count, "a key from 1.5 counts for every queue");
            var copy = new WarningPlanner();
            copy.Load(p.Serialize());
            Equal(p.Serialize(), copy.Serialize(), "scoped keys persist");
            copy.Prune(T("13:00").AddDays(2));
            Equal(0, copy.Notified.Count, "scoped keys are pruned");
        }

        private static void ExtraCells()
        {
            var day = new DateTime(2026, 12, 1);
            var e = new EmergencyOutage();
            e.Start = day.AddHours(9);
            e.End = day.AddHours(10).AddMinutes(10);
            var r = new RepairWork("repair_x", day.AddHours(8), day.AddHours(17), null);
            var cells = NextBlackout.ExtraCells(day, new[] { e }, new[] { r });
            Equal(0, (int)cells[15], "07:30 nothing");
            Equal(2, (int)cells[16], "08:00 repair");
            Equal(1, (int)cells[18], "09:00 emergency wins");
            Equal(1, (int)cells[20], "10:00-10:30 partly emergency");
            Equal(2, (int)cells[21], "10:30 repair again");
            Equal(0, (int)cells[34], "17:00 nothing");
            True(NextBlackout.ExtraCells(day.AddDays(1), new[] { e }, new[] { r }) == null, "nothing tomorrow");
        }

        private static void NextEmergency()
        {
            var page = new ParsedPage();
            var grid = new DaySchedule(new DateTime(2026, 10, 28));
            var off = new bool[Slots.PerDay];
            off[40] = off[41] = true;                         // 20:00-21:00
            grid.AddRow("5.2", off);
            page.Days.Add(grid);
            var e = new EmergencyOutage();
            e.Start = T("09:00");
            e.EstimatedEnd = T("17:00");
            e.End = T("17:00");
            var uk = Strings.Ukrainian();
            var v = NextBlackout.Describe(uk, page, "5.2", T("12:00"), new[] { e });
            Equal(uk.EmergencyNow, v.Caption, "caption");
            Equal("09:00–17:00", v.Range, "range");
            Equal("орієнтовно до 17:00", v.Countdown, "countdown");
            True(v.PowerOff, "power off");
            Near(3.0 / 8, v.Progress, "progress");
            e.Overdue = true;
            v = NextBlackout.Describe(uk, page, "5.2", T("17:30"), new[] { e });
            Equal("09:00–--:--", v.Range, "overdue: end unknown");
            Equal(uk.EmergencyUnknownEnd, v.Countdown, "overdue text");
            e.Finished = true;
            v = NextBlackout.Describe(uk, page, "5.2", T("19:00"), new[] { e });
            Equal(uk.NextBlackout, v.Caption, "finished: back to the schedule");
            Equal("20:00–21:00", v.Range, "next planned");
        }

        private static void EmergencyDeliveryRules()
        {
            var planned = new List<BlackoutSeries> { new BlackoutSeries(T("14:00"), T("16:00")) };
            var inside = new EmergencyEvent(EmergencyEventKind.Start, "pw", T("14:30"), T("15:30"), false, false);
            Equal(EmergencyDelivery.Drop, EmergencyLedger.Delivery(inside, T("14:35"), planned, true), "start inside a warned outage");
            Equal(EmergencyDelivery.Send, EmergencyLedger.Delivery(inside, T("14:35"), planned, false), "planned warnings off");
            var longer = new EmergencyEvent(EmergencyEventKind.Start, "pw", T("15:00"), T("18:00"), false, false);
            Equal(EmergencyDelivery.Prolong, EmergencyLedger.Delivery(longer, T("15:05"), planned, true), "lasts longer");
            var outside = new EmergencyEvent(EmergencyEventKind.Start, "pw", T("10:00"), T("12:00"), false, false);
            Equal(EmergencyDelivery.Send, EmergencyLedger.Delivery(outside, T("10:05"), planned, true), "outside");
            var end = new EmergencyEvent(EmergencyEventKind.End, "pw", T("12:00"), T("15:00"), false, true);
            Equal(EmergencyDelivery.Drop, EmergencyLedger.Delivery(end, T("14:10"), planned, false), "end while the schedule is off");
            Equal(EmergencyDelivery.Send, EmergencyLedger.Delivery(end, T("16:10"), planned, false), "end after");
        }

        private static void LedgerJson()
        {
            List<EmergencyEvent> events;
            var entries = EmergencyLedger.Reconcile(new List<LedgerEntry>(),
                new List<EmergencyRecord> { new EmergencyRecord("pw_2026-10-28T09:00", T("09:00"), null, "МО") }, T("09:10"), out events);
            Equal(1, events.Count, "start");
            var copy = EmergencyLedger.FromJson(Json.Parse(Json.Write(EmergencyLedger.ToJson(entries))));
            Equal(Json.Write(EmergencyLedger.ToJson(entries)), Json.Write(EmergencyLedger.ToJson(copy)), "round trip");
            Equal(0, EmergencyLedger.FromJson(Json.Parse("[{\"id\":\"x\"},5,null]")).Count, "broken entries skipped");
            EmergencyLedger.Reconcile(copy, null, T("09:20"), out events);
            Equal(0, events.Count, "failed request: nothing");
            var outages = EmergencyLedger.Outages(copy, T("09:20"));
            True(outages[0].ActiveAt(T("09:20")) && outages[0].Overdue, "no estimate: active, end unknown");
        }

        private static void EmergencyTexts()
        {
            var uk = Strings.Ukrainian();
            string text;
            var now = T("12:00");
            var title = uk.EmergencyToast(new EmergencyEvent(EmergencyEventKind.Start, "pw", T("11:50"), T("17:00"), false, false), false, now, out text);
            Equal("Аварійне відключення", title, "start title");
            Equal("Початок: 11:50. Орієнтовне відновлення: 17:00.", text, "start text");
            title = uk.EmergencyToast(new EmergencyEvent(EmergencyEventKind.Start, "pw", T("13:00"), null, true, false), false, now, out text);
            Equal("Заплановано аварійне відключення", title, "upcoming");
            Equal("Початок: 13:00. Час відновлення невідомий.", text, "no estimate");
            title = uk.EmergencyToast(new EmergencyEvent(EmergencyEventKind.End, "pw", T("09:00"), T("17:00"), false, true), false, now, out text);
            Equal("Аварійне відключення скасовано", title, "early end");
            Equal("Відключення зникло зі списку до 17:00: світло, імовірно, вже є.", text, "early end text");
            title = uk.EmergencyToast(new EmergencyEvent(EmergencyEventKind.EtaChanged, "pw", T("09:00"), T("09:00").AddDays(1), false, false), false, now, out text);
            Equal("Нове орієнтовне відновлення: 09:00 (29.10).", text, "another day shows its date");
            uk.EmergencyToast(new EmergencyEvent(EmergencyEventKind.Start, "pw", T("14:30"), T("18:00"), false, false), true, now, out text);
            Equal("Нове орієнтовне відновлення: 18:00.", text, "prolonged planned outage");
            Equal("Черга 5.2 · побутові споживачі · непобутові (юридичні) споживачі",
                uk.VariantText(new HouseVariant("5.2", null, new[] { ConsumerType.Household, ConsumerType.Business })), "variant text");
        }
    }
}
