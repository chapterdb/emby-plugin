using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using ChapterDB.Emby.Core.Json;

namespace ChapterDB.Emby.Core.Api
{
    /// <summary>
    /// The upgrade offer a ChapterDB server may attach to a 429 for the monthly allowance or the read burst limit
    /// (<c>upgrade</c> in the JSON body). <see cref="Url"/> is set only when it points at https://chapterdb.net or at the
    /// configured server's own origin, so the settings page may show it as a link. Old servers send none.
    /// </summary>
    public sealed class UpgradeOffer
    {
        public UpgradeOffer(string message, string url)
        {
            Message = message;
            Url = url;
        }

        public string Message { get; }

        public string Url { get; }

        public override bool Equals(object obj) => obj is UpgradeOffer o && o.Message == Message && o.Url == Url;

        public override int GetHashCode() => (Message ?? string.Empty).GetHashCode() ^ (Url ?? string.Empty).GetHashCode();

        public Dictionary<string, object> ToJson() => new Dictionary<string, object> { ["message"] = Message, ["url"] = Url };

        public static UpgradeOffer FromJson(object o)
        {
            string message = UpgradeOffers.Clean(JsonGet.Str(o, "message"));
            // Checked against the configured server when it was received; saved state is the plugin's own file.
            string url = JsonGet.Str(o, "url");
            return message.Length == 0 ? null : new UpgradeOffer(message, UpgradeOffers.IsLinkable(url) ? url : null);
        }
    }

    public static class UpgradeOffers
    {
        public const int MaxLength = 300;
        public const string PlansUrl = "https://chapterdb.net/membership";

        /// <summary>The offer in a 429 body, or null: old servers send none, and anything malformed counts as none.</summary>
        public static UpgradeOffer Parse(string body, Uri server)
        {
            if (string.IsNullOrEmpty(body) || body.Length > 64 * 1024)
            {
                return null;
            }

            object root;
            try
            {
                root = JsonText.Parse(body);
            }
            catch (FormatException)
            {
                return null;
            }

            var up = JsonGet.Obj(root, "upgrade");
            if (up == null)
            {
                return null;
            }

            var next = JsonGet.Obj(up, "next");
            // The first link that may be shown: an untrusted one is neither linked nor written into the message.
            string url = new[] { next != null ? JsonGet.Str(next, "url") : null, JsonGet.Str(up, "url"), JsonGet.Str(up, "plans_url") }
                .FirstOrDefault(u => IsTrusted(u, server));
            string message = Clean(JsonGet.Str(up, "message"));
            if (message.Length == 0)
            {
                message = Build(up, next, url);
            }

            return message.Length == 0 ? null : new UpgradeOffer(message, url);
        }

        private static string Build(IDictionary<string, object> up, IDictionary<string, object> next, string url)
        {
            var line = new StringBuilder("ChapterDB ");
            line.Append(JsonGet.Str(up, "scope") == "month" ? "monthly allowance used" : "read limit reached");
            long? used = NonNegative(JsonGet.Long(up, "used")), allowance = NonNegative(JsonGet.Long(up, "allowance"));
            if (used != null && allowance != null)
            {
                line.Append(string.Format(CultureInfo.InvariantCulture, " ({0:N0}/{1:N0})", used.Value, allowance.Value));
            }

            string name = next != null ? Clean(JsonGet.Str(next, "name")) : string.Empty;
            long? monthly = next != null ? NonNegative(JsonGet.Long(next, "monthly")) : null;
            string price = next != null ? Clean(JsonGet.Str(next, "price")) : string.Empty;
            if (name.Length > 0 && monthly != null)
            {
                line.Append(string.Format(CultureInfo.InvariantCulture, ". {0} gives {1:N0}/month", name, monthly.Value));
                if (price.Length > 0)
                {
                    line.Append(" for ").Append(price);
                }
            }
            else if (name.Length > 0)
            {
                line.Append(". Next plan: ").Append(name);
            }
            else if (url == null)
            {
                return string.Empty; // nothing to offer
            }
            else
            {
                line.Append(". Compare plans");
            }

            if (url != null)
            {
                line.Append(": ").Append(url);
            }

            return Clean(line.ToString());
        }

        /// <summary>Text only: control characters become spaces, runs of white space collapse, at most 300 characters.</summary>
        public static string Clean(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            var text = new StringBuilder(value.Length);
            foreach (char c in value)
            {
                text.Append(char.IsControl(c) ? ' ' : c);
            }

            string cleaned = string.Join(" ", text.ToString().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0));
            return cleaned.Length > MaxLength ? cleaned.Substring(0, MaxLength) : cleaned;
        }

        /// <summary>https://chapterdb.net/..., or the configured server's own scheme, host and port.</summary>
        public static bool IsTrusted(string url, Uri server)
        {
            if (!IsWebUrl(url) || !Uri.TryCreate(url, UriKind.Absolute, out var u) || !string.IsNullOrEmpty(u.UserInfo))
            {
                return false;
            }

            if (u.Scheme == Uri.UriSchemeHttps && u.IsDefaultPort && string.Equals(u.Host, "chapterdb.net", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return server != null
                && Uri.Compare(u, server, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0;
        }

        /// <summary>An http(s) address without credentials, white space or control characters.</summary>
        public static bool IsLinkable(string value)
            => IsWebUrl(value) && Uri.TryCreate(value, UriKind.Absolute, out var u) && string.IsNullOrEmpty(u.UserInfo);

        private static bool IsWebUrl(string value)
            => value != null && value.Length <= MaxLength && !value.Any(c => char.IsWhiteSpace(c) || char.IsControl(c))
                && Uri.TryCreate(value, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp);

        private static long? NonNegative(long? n) => n != null && n.Value >= 0 ? n : null;
    }

    /// <summary>One plan from the server's public GET /v1/membership: API units a month and the price (none for free).</summary>
    public sealed class MembershipPlan
    {
        public string Tier { get; set; }

        public long Monthly { get; set; }

        public long? PriceCents { get; set; }
    }

    public static class MembershipPlans
    {
        private static readonly Dictionary<string, string> Names = new Dictionary<string, string>
        {
            ["member"] = "Free", ["supporter"] = "Supporter", ["supporter_plus"] = "Supporter Plus", ["patron"] = "Patron",
        };

        /// <summary>Plans from a /v1/membership body, cheapest first; null when it has none.</summary>
        public static List<MembershipPlan> Parse(string body)
        {
            if (string.IsNullOrEmpty(body) || body.Length > 256 * 1024)
            {
                return null;
            }

            object root;
            try
            {
                root = JsonText.Parse(body);
            }
            catch (FormatException)
            {
                return null;
            }

            var tiers = JsonGet.Obj(root, "tiers");
            if (tiers == null)
            {
                return null;
            }

            var prices = JsonGet.Obj(root, "prices");
            var list = new List<MembershipPlan>();
            foreach (var tier in tiers)
            {
                if (tier.Key.Length == 0 || tier.Key.Length > 40 || !(tier.Value is IDictionary<string, object>)
                    || !(JsonGet.Long(tier.Value, "monthly") is long monthly) || monthly <= 0)
                {
                    continue;
                }

                long? price = prices != null && JsonGet.Long(prices, tier.Key) is long cents && cents >= 0 ? cents : (long?)null;
                list.Add(new MembershipPlan { Tier = UpgradeOffers.Clean(tier.Key), Monthly = monthly, PriceCents = price });
            }

            return list.Count == 0 ? null : list.OrderBy(t => t.Monthly).ToList();
        }

        /// <summary>"Free: 500 API units/month · Supporter 25,000 · …" for the settings page.</summary>
        public static string Describe(IReadOnlyList<MembershipPlan> plans)
        {
            if (plans == null || plans.Count == 0)
            {
                return null;
            }

            return string.Join(" · ", plans.Select((p, i) =>
            {
                string name = Names.TryGetValue(p.Tier, out var n) ? n
                    : CultureInfo.InvariantCulture.TextInfo.ToTitleCase(p.Tier.Replace('_', ' '));
                string units = p.Monthly.ToString("N0", CultureInfo.InvariantCulture);
                return i == 0 ? name + ": " + units + " API units/month" : name + " " + units;
            }));
        }
    }
}
