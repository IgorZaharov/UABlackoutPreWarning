// UABlackoutPreWarning - warns before scheduled power outages (ZTOE schedule).
// Copyright (C) 2026 Igor Zakharov
// Licensed under the GNU General Public License v3.0 or later. See LICENSE.
//
// Remembers the emergencies of one address between PowerOn checks and decides what to announce.
// Ported from the Android app (core/EmergencyLedger.kt, OutageEngine.resolveEmergency and
// emergencyDelivery; spec/NOTIFICATIONS.md section 2). Golden cases: tests/Fixtures/vectors.

using System;
using System.Collections.Generic;

namespace UABlackoutPreWarning.Core
{
    /// <summary>One emergency seen for an address, with what has already been announced about it.</summary>
    public sealed class LedgerEntry
    {
        public string Id;
        public DateTime Start;
        public DateTime? EstimatedEnd;
        public string Label;
        public DateTime FirstSeen;
        public DateTime LastSeen;
        public DateTime? ClosedAt;
        public bool StartEmitted;
        public bool EndEmitted;
        public DateTime? LastEmittedEta;

        public LedgerEntry Copy()
        {
            return (LedgerEntry)MemberwiseClone();
        }
    }

    public enum EmergencyEventKind
    {
        Start,
        EtaChanged,
        End
    }

    /// <summary>A change worth a notification.</summary>
    public sealed class EmergencyEvent
    {
        public EmergencyEvent(EmergencyEventKind kind, string entryId, DateTime start, DateTime? eta, bool upcoming, bool earlyEnd)
        {
            Kind = kind;
            EntryId = entryId;
            Start = start;
            Eta = eta;
            Upcoming = upcoming;
            EarlyEnd = earlyEnd;
        }

        public EmergencyEventKind Kind { get; private set; }
        public string EntryId { get; private set; }
        public DateTime Start { get; private set; }
        public DateTime? Eta { get; private set; }

        /// <summary>Start only: the outage begins in the future.</summary>
        public bool Upcoming { get; private set; }

        /// <summary>End only: it left the list before its estimated restore (restored early or cancelled).</summary>
        public bool EarlyEnd { get; private set; }

        /// <summary>Dedupe key; each key is announced at most once.</summary>
        public string Key(string addressKey)
        {
            switch (Kind)
            {
                case EmergencyEventKind.Start: return "emerg_start_" + addressKey + "_" + PowerOn.Stamp(Start);
                case EmergencyEventKind.EtaChanged:
                    return "emerg_change_" + addressKey + "_" + PowerOn.Stamp(Start) + "_" + (Eta.HasValue ? PowerOn.Stamp(Eta.Value) : "null");
                default: return "emerg_end_" + addressKey + "_" + PowerOn.Stamp(Start);
            }
        }
    }

    /// <summary>An emergency as the app shows it (strip, status card).</summary>
    public sealed class EmergencyOutage
    {
        public string Id;
        public DateTime Start;
        /// <summary>Effective end: the estimate, "now" while overdue, or when it left the list.</summary>
        public DateTime End;
        public DateTime? EstimatedEnd;
        public string Label;
        /// <summary>Still listed after its estimate, within the 60 minute grace: treated as active.</summary>
        public bool Overdue;
        /// <summary>Over: left the list, or listed but more than 60 minutes past its estimate.</summary>
        public bool Finished;

        public bool ActiveAt(DateTime now)
        {
            return !Finished && Start <= now && (Overdue || now < End);
        }
    }

    public enum EmergencyDelivery
    {
        Send,
        /// <summary>Started inside a warned planned outage and lasts longer: sent as "restoration time changed".</summary>
        Prolong,
        Drop
    }

    public static class EmergencyLedger
    {
        public const int OverdueGraceMinutes = 60;
        public const int RetentionHours = 48;
        public const int EtaChangeMinutes = 10;

        /// <summary>
        /// Updates <paramref name="entries"/> with a PowerOn answer. <paramref name="records"/> null means the request
        /// failed: nothing changes and nothing is announced, so a network error never looks like "power is back".
        /// An empty list is a confirmed "no emergency".
        /// </summary>
        public static List<LedgerEntry> Reconcile(IList<LedgerEntry> entries, IList<EmergencyRecord> records, DateTime now,
            out List<EmergencyEvent> events)
        {
            events = new List<EmergencyEvent>();
            var pruned = Prune(entries, now);
            if (records == null) return pruned;

            var byId = new Dictionary<string, LedgerEntry>(StringComparer.Ordinal);
            foreach (var e in pruned) byId[e.Id] = e;
            var listed = new HashSet<string>(StringComparer.Ordinal);
            foreach (var r in records) listed.Add(r.Id);
            var vanished = pruned.FindAll(delegate(LedgerEntry e) { return !e.ClosedAt.HasValue && !listed.Contains(e.Id); });
            var absorbed = new HashSet<string>(StringComparer.Ordinal);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var outIds = new List<string>();
            var output = new Dictionary<string, LedgerEntry>(StringComparer.Ordinal);

            foreach (var rec in records)
            {
                if (!seen.Add(rec.Id)) continue;
                bool stale = IsStale(rec.Start, rec.EstimatedEnd, now);
                LedgerEntry old;
                byId.TryGetValue(rec.Id, out old);
                LedgerEntry continued = null;
                if (old == null)
                {
                    continued = vanished.Find(delegate(LedgerEntry v) { return !absorbed.Contains(v.Id) && Overlaps(v, rec); });
                }
                LedgerEntry e;
                if (continued != null)
                {
                    absorbed.Add(continued.Id);
                    e = NewEntry(rec, now, continued.EndEmitted);
                    e.FirstSeen = continued.FirstSeen;
                    e.StartEmitted = continued.StartEmitted;
                    e.LastEmittedEta = continued.LastEmittedEta;
                    if (!stale && e.StartEmitted && !e.EndEmitted) CheckEta(e, rec, events);
                }
                else if (old == null)
                {
                    e = NewEntry(rec, now, stale);
                    if (!stale) events.Add(new EmergencyEvent(EmergencyEventKind.Start, rec.Id, rec.Start, rec.EstimatedEnd, now < rec.Start, false));
                }
                else if (old.ClosedAt.HasValue)
                {
                    if (stale)
                    {
                        e = old.Copy();
                        e.LastSeen = now;
                    }
                    else
                    {
                        e = NewEntry(rec, now, false);
                        e.FirstSeen = old.FirstSeen;
                        events.Add(new EmergencyEvent(EmergencyEventKind.Start, rec.Id, rec.Start, rec.EstimatedEnd, now < rec.Start, false));
                    }
                }
                else
                {
                    e = old.Copy();
                    e.LastSeen = now;
                    e.EstimatedEnd = rec.EstimatedEnd;
                    e.Label = rec.Label ?? old.Label;
                    if (!stale && old.StartEmitted && !old.EndEmitted) CheckEta(e, rec, events);
                }
                output[rec.Id] = e;
                outIds.Add(rec.Id);
            }

            foreach (var old in pruned)
            {
                if (seen.Contains(old.Id)) continue;
                if (old.ClosedAt.HasValue)
                {
                    output[old.Id] = old;
                    outIds.Add(old.Id);
                    continue;
                }
                // Taken over by a new record, or covered by a listed one: the outage goes on, nothing ended.
                if (absorbed.Contains(old.Id)) continue;
                bool covered = false;
                foreach (var r in records)
                {
                    if (Overlaps(old, r)) covered = true;
                }
                if (covered) continue;
                var est = old.EstimatedEnd;
                bool wasStale = est.HasValue && (now - est.Value).TotalMinutes > OverdueGraceMinutes;
                bool silent = old.EndEmitted || wasStale || !old.StartEmitted;
                var closed = old.Copy();
                closed.ClosedAt = now;
                closed.EndEmitted = true;
                output[old.Id] = closed;
                outIds.Add(old.Id);
                if (!silent)
                {
                    events.Add(new EmergencyEvent(EmergencyEventKind.End, old.Id, old.Start, est, false, est.HasValue && now < est.Value));
                }
            }

            var result = new List<LedgerEntry>();
            foreach (var id in outIds) result.Add(output[id]);
            return result;
        }

        private static void CheckEta(LedgerEntry e, EmergencyRecord rec, List<EmergencyEvent> events)
        {
            var newEta = rec.EstimatedEnd;
            var last = e.LastEmittedEta;
            if (newEta.HasValue && !last.HasValue)
            {
                e.LastEmittedEta = newEta;      // the first estimate is adopted silently
            }
            else if (newEta.HasValue && Math.Abs((newEta.Value - last.Value).TotalMinutes) >= EtaChangeMinutes)
            {
                events.Add(new EmergencyEvent(EmergencyEventKind.EtaChanged, rec.Id, rec.Start, newEta, false, false));
                e.LastEmittedEta = newEta;
            }
        }

        /// <summary>The entry's time and the record's time overlap or touch; a missing estimate is open-ended.</summary>
        private static bool Overlaps(LedgerEntry e, EmergencyRecord r)
        {
            return (!r.EstimatedEnd.HasValue || e.Start <= r.EstimatedEnd.Value) &&
                   (!e.EstimatedEnd.HasValue || r.Start <= e.EstimatedEnd.Value);
        }

        private static LedgerEntry NewEntry(EmergencyRecord rec, DateTime now, bool announced)
        {
            var e = new LedgerEntry();
            e.Id = rec.Id;
            e.Start = rec.Start;
            e.EstimatedEnd = rec.EstimatedEnd;
            e.Label = rec.Label;
            e.FirstSeen = now;
            e.LastSeen = now;
            e.StartEmitted = true;
            e.EndEmitted = announced;
            e.LastEmittedEta = rec.EstimatedEnd;
            return e;
        }

        /// <summary>Listed, but more than the grace past its estimate: shown as finished, never announced.</summary>
        public static bool IsStale(DateTime start, DateTime? estimate, DateTime now)
        {
            return estimate.HasValue && now >= estimate.Value && (now - estimate.Value).TotalMinutes > OverdueGraceMinutes;
        }

        public static List<LedgerEntry> Prune(IEnumerable<LedgerEntry> entries, DateTime now)
        {
            var cutoff = now.AddHours(-RetentionHours);
            var result = new List<LedgerEntry>();
            foreach (var e in entries)
            {
                var last = e.ClosedAt ?? e.LastSeen;
                if (last > cutoff) result.Add(e);
            }
            return result;
        }

        /// <summary>The entries as outages for the screen (active, overdue, finished alike), sorted by start.</summary>
        public static List<EmergencyOutage> Outages(IEnumerable<LedgerEntry> entries, DateTime now)
        {
            var list = new List<EmergencyOutage>();
            foreach (var e in entries)
            {
                var o = new EmergencyOutage();
                o.Id = e.Id;
                o.Start = e.Start;
                o.EstimatedEnd = e.EstimatedEnd;
                o.Label = e.Label;
                var est = e.EstimatedEnd;
                if (e.ClosedAt.HasValue)
                {
                    o.End = e.ClosedAt.Value > e.Start ? e.ClosedAt.Value : e.Start;
                    o.Finished = true;
                }
                else if (!est.HasValue)
                {
                    o.End = now > e.Start ? now : e.Start;
                    o.Overdue = now >= e.Start;
                }
                else if (now < est.Value)
                {
                    o.End = est.Value;
                }
                else if ((now - est.Value).TotalMinutes <= OverdueGraceMinutes)
                {
                    o.End = now > est.Value ? now : est.Value;
                    o.Overdue = true;
                }
                else
                {
                    o.End = est.Value;
                    o.Finished = true;
                }
                if (o.End < o.Start) o.End = o.Start;
                list.Add(o);
            }
            PowerOn.StableSort(list, delegate(EmergencyOutage a, EmergencyOutage b) { return a.Start.CompareTo(b.Start); });
            return list;
        }

        /// <summary>
        /// One continuous outage is announced once (spec/NOTIFICATIONS.md 2.4a): an emergency that starts inside a
        /// planned outage the user was warned about is dropped, or sent as a new restoration time when it lasts
        /// longer; an end while the schedule still has the power off is dropped.
        /// </summary>
        public static EmergencyDelivery Delivery(EmergencyEvent ev, DateTime now, IList<BlackoutSeries> planned, bool plannedAlertsOn)
        {
            if (ev.Kind == EmergencyEventKind.EtaChanged) return EmergencyDelivery.Send;
            if (ev.Kind == EmergencyEventKind.End)
            {
                foreach (var p in planned)
                {
                    if (p.Start <= now && now < p.End) return EmergencyDelivery.Drop;
                }
                return EmergencyDelivery.Send;
            }
            if (!plannedAlertsOn) return EmergencyDelivery.Send;
            foreach (var p in planned)
            {
                if (p.Start <= ev.Start && ev.Start <= p.End)
                {
                    return ev.Eta.HasValue && ev.Eta.Value > p.End ? EmergencyDelivery.Prolong : EmergencyDelivery.Drop;
                }
            }
            return EmergencyDelivery.Send;
        }

        // ---- persistence (JSON) ---------------------------------------------------------------

        public static List<object> ToJson(IEnumerable<LedgerEntry> entries)
        {
            var list = new List<object>();
            foreach (var e in entries)
            {
                var o = new Dictionary<string, object>(StringComparer.Ordinal);
                o["id"] = e.Id;
                o["start"] = PowerOn.Stamp(e.Start);
                o["estimatedEnd"] = Stamp(e.EstimatedEnd);
                o["label"] = e.Label;
                o["firstSeen"] = PowerOn.Stamp(e.FirstSeen);
                o["lastSeen"] = PowerOn.Stamp(e.LastSeen);
                o["closedAt"] = Stamp(e.ClosedAt);
                o["startEmitted"] = e.StartEmitted;
                o["endEmitted"] = e.EndEmitted;
                o["lastEmittedEta"] = Stamp(e.LastEmittedEta);
                list.Add(o);
            }
            return list;
        }

        /// <summary>Entries from <see cref="ToJson"/>; broken entries are skipped.</summary>
        public static List<LedgerEntry> FromJson(object value)
        {
            var result = new List<LedgerEntry>();
            var list = Json.AsArray(value);
            if (list == null) return result;
            foreach (var item in list)
            {
                var o = Json.AsObject(item);
                if (o == null) continue;
                var id = Json.GetString(o, "id");
                var start = PowerOn.ParseStamp(Json.GetString(o, "start"));
                var firstSeen = PowerOn.ParseStamp(Json.GetString(o, "firstSeen"));
                var lastSeen = PowerOn.ParseStamp(Json.GetString(o, "lastSeen"));
                if (string.IsNullOrEmpty(id) || !start.HasValue || !lastSeen.HasValue) continue;
                var e = new LedgerEntry();
                e.Id = id;
                e.Start = start.Value;
                e.EstimatedEnd = PowerOn.ParseStamp(Json.GetString(o, "estimatedEnd"));
                e.Label = Json.GetString(o, "label");
                e.FirstSeen = firstSeen ?? lastSeen.Value;
                e.LastSeen = lastSeen.Value;
                e.ClosedAt = PowerOn.ParseStamp(Json.GetString(o, "closedAt"));
                e.StartEmitted = Json.GetBool(o, "startEmitted") ?? true;
                e.EndEmitted = Json.GetBool(o, "endEmitted") ?? false;
                e.LastEmittedEta = PowerOn.ParseStamp(Json.GetString(o, "lastEmittedEta"));
                result.Add(e);
            }
            return result;
        }

        private static string Stamp(DateTime? t)
        {
            return t.HasValue ? PowerOn.Stamp(t.Value) : null;
        }
    }
}
