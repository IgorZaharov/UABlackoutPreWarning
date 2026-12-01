// UABlackoutPreWarning - warns before scheduled power outages (ZTOE schedule).
// Copyright (C) 2026 Igor Zakharov
// Licensed under the GNU General Public License v3.0 or later. See LICENSE.

using System;
using System.Collections.Generic;
using UABlackoutPreWarning.Core;

namespace UABlackoutPreWarning
{
    /// <summary>What the app knows about one saved address from PowerOn.</summary>
    internal sealed class AddressState
    {
        public List<LedgerEntry> Ledger = new List<LedgerEntry>();
        public List<RepairWork> Repairs = new List<RepairWork>();
        /// <summary>Kyiv time of the last answer PowerOn gave (null: never).</summary>
        public DateTime? CheckedAt;
        /// <summary>Why the last check failed, or null.</summary>
        public string Error;
        /// <summary>The address is not on PowerOn.</summary>
        public bool Unresolved;
    }

    /// <summary>
    /// The emergency state of all addresses, kept in the registry: the ledger of each address
    /// (value "EmergencyLedger", keyed by the address key) and the keys of notifications already shown
    /// ("EmergencyNotified", kept 7 days, at most 300).
    /// </summary>
    internal sealed class EmergencyStore
    {
        private const string LedgerValue = "EmergencyLedger", NotifiedValue = "EmergencyNotified";
        private const int MaxNotified = 300;

        private readonly RegistrySettingsStore registry;
        private readonly Dictionary<string, AddressState> states = new Dictionary<string, AddressState>(StringComparer.Ordinal);
        private readonly List<KeyValuePair<string, DateTime>> notified = new List<KeyValuePair<string, DateTime>>();

        public EmergencyStore(RegistrySettingsStore registry)
        {
            this.registry = registry;
            var ledgers = Json.AsObject(Parse(registry.LoadText(LedgerValue)));
            if (ledgers != null)
            {
                foreach (var pair in ledgers)
                {
                    var state = new AddressState();
                    state.Ledger = EmergencyLedger.FromJson(pair.Value);
                    states[pair.Key] = state;
                }
            }
            foreach (var item in Json.AsArray(Parse(registry.LoadText(NotifiedValue))) ?? new List<object>())
            {
                var a = Json.AsArray(item);
                if (a == null || a.Count < 2) continue;
                var at = PowerOn.ParseStamp(a[1] as string);
                if (a[0] is string && at.HasValue) notified.Add(new KeyValuePair<string, DateTime>((string)a[0], at.Value));
            }
        }

        private static object Parse(string text)
        {
            object value;
            return Json.TryParse(text, out value) ? value : null;
        }

        /// <summary>The state of the address with this key (created empty when unknown).</summary>
        public AddressState For(string addressKey)
        {
            AddressState state;
            if (!states.TryGetValue(addressKey, out state))
            {
                state = new AddressState();
                states[addressKey] = state;
            }
            return state;
        }

        /// <summary>Forgets addresses that are no longer saved.</summary>
        public void Keep(IEnumerable<SavedAddress> addresses)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var a in addresses) keys.Add(a.Key);
            foreach (var key in new List<string>(states.Keys))
            {
                if (!keys.Contains(key)) states.Remove(key);
            }
        }

        public bool WasNotified(string key)
        {
            return notified.Exists(delegate(KeyValuePair<string, DateTime> p) { return p.Key == key; });
        }

        public void MarkNotified(string key, DateTime now)
        {
            if (WasNotified(key)) return;
            notified.Add(new KeyValuePair<string, DateTime>(key, now));
        }

        /// <summary>Writes the ledgers and the notified keys (old ones pruned) to the registry.</summary>
        public void Save(DateTime now)
        {
            notified.RemoveAll(delegate(KeyValuePair<string, DateTime> p) { return p.Value < now.AddDays(-7); });
            while (notified.Count > MaxNotified) notified.RemoveAt(0);
            var list = new List<object>();
            foreach (var p in notified) list.Add(new List<object> { p.Key, PowerOn.Stamp(p.Value) });
            registry.SaveText(NotifiedValue, Json.Write(list));

            var ledgers = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var pair in states)
            {
                var entries = EmergencyLedger.Prune(pair.Value.Ledger, now);
                if (entries.Count > 0) ledgers[pair.Key] = EmergencyLedger.ToJson(entries);
            }
            registry.SaveText(LedgerValue, Json.Write(ledgers));
        }
    }
}
