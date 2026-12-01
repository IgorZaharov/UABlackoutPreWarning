// UABlackoutPreWarning - warns before scheduled power outages (ZTOE schedule).
// Copyright (C) 2026 Igor Zakharov
// Licensed under the GNU General Public License v3.0 or later. See LICENSE.
//
// Ported from the Android app (IgorZaharov/Android-ZTBlackoutPreWarning, core/AddressKeys.kt and
// core/HouseVariants.kt; spec/ADDRESS_KEY.md). The golden cases are in tests/Fixtures/vectors.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace UABlackoutPreWarning.Core
{
    /// <summary>Text clean-up shared by the street and house keys.</summary>
    public static class TextNorm
    {
        private static readonly Regex NumericEntity = new Regex("&#([xX][0-9a-fA-F]+|[0-9]+);", RegexOptions.CultureInvariant);
        private static readonly Regex NamedEntity = new Regex("&([a-zA-Z]+);", RegexOptions.CultureInvariant);

        private static readonly Dictionary<string, string> Named = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "amp", "&" }, { "lt", "<" }, { "gt", ">" }, { "quot", "\"" }, { "apos", "'" }, { "nbsp", " " },
            { "rsquo", "’" }, { "lsquo", "‘" }, { "ndash", "–" }, { "mdash", "—" },
            { "laquo", "«" }, { "raquo", "»" }, { "hellip", "…" }
        };

        /// <summary>All apostrophe-like characters seen in street names.</summary>
        public const string Apostrophes = "'’ʼ‘´`ʻ′";

        /// <summary>Decodes numeric and common named entities; repeats so "&amp;amp;#039;" also becomes "'".</summary>
        public static string DecodeEntities(string raw)
        {
            var s = raw ?? "";
            for (int pass = 0; pass < 3; pass++)
            {
                if (s.IndexOf('&') < 0) return s;
                var before = s;
                s = NumericEntity.Replace(s, delegate(Match m)
                {
                    var v = m.Groups[1].Value;
                    int cp;
                    bool ok = v[0] == 'x' || v[0] == 'X'
                        ? int.TryParse(v.Substring(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out cp)
                        : int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out cp);
                    if (!ok || cp < 1 || cp > 0x10FFFF || (cp >= 0xD800 && cp <= 0xDFFF)) return m.Value;
                    return char.ConvertFromUtf32(cp);
                });
                s = NamedEntity.Replace(s, delegate(Match m)
                {
                    string value;
                    return Named.TryGetValue(m.Groups[1].Value.ToLowerInvariant(), out value) ? value : m.Value;
                });
                if (s == before) return s;
            }
            return s;
        }

        /// <summary>
        /// Maps letters that look the same in Latin and Cyrillic to one letter, so "16A" (Latin) and "16А"
        /// (Cyrillic) compare equal. Input must already be lower-case.
        /// </summary>
        public static string Skeleton(string lower)
        {
            var sb = new StringBuilder(lower.Length);
            foreach (var ch in lower)
            {
                char mapped;
                sb.Append(Confusable.TryGetValue(ch, out mapped) ? mapped : ch);
            }
            return sb.ToString();
        }

        private static readonly Dictionary<char, char> Confusable = new Dictionary<char, char>
        {
            { 'а', 'a' }, { 'в', 'b' }, { 'с', 'c' }, { 'е', 'e' }, { 'н', 'h' }, { 'і', 'i' },
            { 'к', 'k' }, { 'м', 'm' }, { 'о', 'o' }, { 'р', 'p' }, { 'т', 't' }, { 'х', 'x' }, { 'у', 'y' }
        };

        internal static string RemoveApostrophes(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (var ch in s)
            {
                if (Apostrophes.IndexOf(ch) < 0) sb.Append(ch);
            }
            return sb.ToString();
        }
    }

    /// <summary>A comparison key for street names (apostrophes, case, spacing and type words do not matter).</summary>
    public static class StreetKey
    {
        private static readonly Regex InitialDotSpace = new Regex(@"(?<![\p{L}\p{N}])(\p{L})\.\s+(?=\p{L})", RegexOptions.CultureInvariant);
        private static readonly Regex Spaces = new Regex(@"[\s ​]+", RegexOptions.CultureInvariant);

        private static readonly Dictionary<string, string> Types = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "вулиця", "вул" }, { "вул", "вул" },
            { "провулок", "пров" }, { "пров", "пров" }, { "пр-к", "пров" },
            { "проспект", "просп" }, { "просп", "просп" }, { "пр-т", "просп" },
            { "бульвар", "б-р" }, { "бульв", "б-р" }, { "бул", "б-р" }, { "б-р", "б-р" },
            { "площа", "пл" }, { "пл", "пл" },
            { "проїзд", "пр-д" }, { "пр-д", "пр-д" },
            { "узвіз", "узв" }, { "узв", "узв" },
            { "тупик", "туп" }, { "туп", "туп" },
            { "набережна", "наб" }, { "наб", "наб" },
            { "шосе", "шосе" },
            { "майдан", "майдан" }, { "м-н", "майдан" }
        };

        /// <summary>True for a street-type word ("вул.", "Провулок", "б-р"), compared lower-case without trailing dots.</summary>
        public static bool IsTypeWord(string token)
        {
            return token != null && Types.ContainsKey(token.ToLowerInvariant().TrimEnd('.'));
        }

        /// <summary>The key of <paramref name="raw"/> (spec/ADDRESS_KEY.md section 3).</summary>
        public static string Of(string raw)
        {
            var s = TextNorm.DecodeEntities(raw ?? "").ToLowerInvariant();
            s = TextNorm.RemoveApostrophes(s);
            s = Spaces.Replace(s, " ").Trim();
            s = InitialDotSpace.Replace(s, "$1.");
            var tokens = new List<string>();
            foreach (var token in s.Split(' '))
            {
                if (token.Length == 0) continue;
                string canonical;
                tokens.Add(Types.TryGetValue(token.TrimEnd('.'), out canonical) ? canonical : token);
            }
            return TextNorm.Skeleton(string.Join(" ", tokens.ToArray()));
        }

        /// <summary>The key without its leading type word ("вул kиїbcьka" -> "kиїbcьka"); "" for a bare type word.</summary>
        public static string Bare(string key)
        {
            if (string.IsNullOrEmpty(key)) return "";
            int space = key.IndexOf(' ');
            if (space < 0) return Types.ContainsValue(key) ? "" : key;
            return Types.ContainsValue(key.Substring(0, space)) ? key.Substring(space + 1) : key;
        }
    }

    /// <summary>A comparison key for house numbers ("34-А", "34 А", "34A" and "34а" are one house).</summary>
    public static class HouseKey
    {
        // "будинок" must come before "буд\.?", otherwise the shorter alternative eats its first letters.
        private static readonly Regex Prefix = new Regex(@"^(?:будинок|буд\.?|№)\s*", RegexOptions.CultureInvariant);
        private static readonly Regex Junk = new Regex("[\\s'\"«»’ʼ`.]+", RegexOptions.CultureInvariant);
        private static readonly Regex HyphenBeforeLetter = new Regex(@"(?<=\p{N})-(?=\p{L})", RegexOptions.CultureInvariant);

        public static string Of(string raw)
        {
            var s = TextNorm.DecodeEntities(raw ?? "").ToLowerInvariant().Trim();
            s = Prefix.Replace(s, "");
            s = Junk.Replace(s, "");
            s = HyphenBeforeLetter.Replace(s, "");
            return TextNorm.Skeleton(s);
        }

        /// <summary>PowerOn "buildingNames" is a comma separated list ("1, 10, 43А, 51а, 14/а").</summary>
        public static List<string> Tokens(string buildingNames)
        {
            var list = new List<string>();
            if (string.IsNullOrEmpty(buildingNames)) return list;
            foreach (var part in buildingNames.Split(',', ';'))
            {
                var t = part.Trim();
                if (t.Length > 0) list.Add(t);
            }
            return list;
        }

        /// <summary>True when the list names <paramref name="house"/> (whole keys only: "1" is not in "12, 14").</summary>
        public static bool ListContains(string buildingNames, string house)
        {
            var target = Of(house);
            if (target.Length == 0) return false;
            foreach (var token in Tokens(buildingNames))
            {
                if (Of(token) == target) return true;
            }
            return false;
        }
    }

    /// <summary>Consumer type of a ztoe house row (the 7th column).</summary>
    public static class ConsumerType
    {
        public const string Household = "household";
        public const string Business = "business";

        /// <summary>"household", "business" or "" when the text names no consumer type. A type code maps to itself.</summary>
        public static string Of(string raw)
        {
            if (string.IsNullOrEmpty(raw) || raw.Trim().Length == 0) return "";
            var s = TextNorm.DecodeEntities(raw).Trim().ToLowerInvariant();
            if (s == Household || s == Business) return s;
            if (s.Contains("непобут") || s.Contains("юридич")) return Business;
            if (s.Contains("побут")) return Household;
            return "";
        }
    }

    /// <summary>One queue (or one status without a queue) of a house, with the consumer types the site lists it for.</summary>
    public sealed class HouseVariant
    {
        public HouseVariant(string queue, string statusText, IList<string> consumers)
        {
            Queue = queue ?? "";
            StatusText = statusText;
            Consumers = new List<string>(consumers ?? new string[0]).AsReadOnly();
        }

        /// <summary>"5.2", or "" when ztoe gives a status text instead of a queue.</summary>
        public string Queue { get; private set; }

        /// <summary>"В цей час не вимикається…" for a house without a queue, else null.</summary>
        public string StatusText { get; private set; }

        public IList<string> Consumers { get; private set; }

        public bool HasConsumer(string type)
        {
            return Consumers.Contains(type);
        }
    }

    /// <summary>A house listed in several ztoe rows (households / non-household, sometimes two queues of one type).</summary>
    public static class HouseVariants
    {
        /// <summary>Folds one table row into <paramref name="variants"/>: same non-empty queue = same variant; all status rows = one variant.</summary>
        public static List<HouseVariant> Add(IList<HouseVariant> variants, string queue, string statusText, string consumerRaw)
        {
            var type = ConsumerType.Of(consumerRaw);
            var q = (queue ?? "").Trim();
            var result = new List<HouseVariant>(variants);
            int idx = result.FindIndex(delegate(HouseVariant v) { return q.Length > 0 ? v.Queue == q : v.Queue.Length == 0; });
            string status = q.Length == 0 && !string.IsNullOrEmpty(statusText) && statusText.Trim().Length > 0 ? statusText : null;
            if (idx < 0)
            {
                result.Add(new HouseVariant(q, status, type.Length == 0 ? new string[0] : new[] { type }));
                return result;
            }
            var existing = result[idx];
            var consumers = new List<string>(existing.Consumers);
            if (type.Length > 0 && !consumers.Contains(type)) consumers.Add(type);
            result[idx] = new HouseVariant(existing.Queue, existing.StatusText ?? status, consumers);
            return result;
        }

        /// <summary>Unites two variant lists (the rows of <paramref name="b"/> come after those of <paramref name="a"/>).</summary>
        public static List<HouseVariant> Union(IList<HouseVariant> a, IList<HouseVariant> b)
        {
            var result = new List<HouseVariant>(a);
            foreach (var v in b)
            {
                if (v.Consumers.Count == 0) result = Add(result, v.Queue, v.StatusText, null);
                else foreach (var c in v.Consumers) result = Add(result, v.Queue, v.StatusText, c);
            }
            return result;
        }

        /// <summary>Households first, then a queue before no queue, otherwise discovery order (stable).</summary>
        public static List<HouseVariant> Ordered(IList<HouseVariant> variants)
        {
            var indexed = new List<KeyValuePair<int, HouseVariant>>();
            for (int i = 0; i < variants.Count; i++) indexed.Add(new KeyValuePair<int, HouseVariant>(i, variants[i]));
            indexed.Sort(delegate(KeyValuePair<int, HouseVariant> x, KeyValuePair<int, HouseVariant> y)
            {
                int c = Rank(x.Value).CompareTo(Rank(y.Value));
                return c != 0 ? c : x.Key.CompareTo(y.Key);
            });
            var result = new List<HouseVariant>();
            foreach (var pair in indexed) result.Add(pair.Value);
            return result;
        }

        private static int Rank(HouseVariant v)
        {
            return (v.HasConsumer(ConsumerType.Household) ? 0 : 2) + (v.Queue.Length > 0 ? 0 : 1);
        }

        /// <summary>
        /// The variant to apply (spec/ADDRESS_KEY.md section 6, rule 5). <paramref name="preferredQueue"/> null: the
        /// first. Otherwise the variant with that queue ("" = the one without a queue) while it still lists one of
        /// <paramref name="preferredConsumers"/> (or none were given); else the first variant that lists one of them;
        /// else the first.
        /// </summary>
        public static HouseVariant Pick(IList<HouseVariant> variants, string preferredQueue, IList<string> preferredConsumers)
        {
            var list = Ordered(variants);
            if (list.Count == 0) return null;
            if (preferredQueue != null)
            {
                var p = preferredQueue.Trim();
                bool anyType = preferredConsumers == null || preferredConsumers.Count == 0;
                foreach (var v in list)
                {
                    if (v.Queue == p && (anyType || SharesType(v, preferredConsumers))) return v;
                }
                if (!anyType)
                {
                    foreach (var v in list)
                    {
                        if (SharesType(v, preferredConsumers)) return v;
                    }
                }
            }
            return list[0];
        }

        private static bool SharesType(HouseVariant v, IList<string> types)
        {
            foreach (var t in types)
            {
                if (v.HasConsumer(t)) return true;
            }
            return false;
        }
    }
}
