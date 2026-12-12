using System.Globalization;
using System.Text.Json;
using Carowinds.Passdown.Application.Catalog;
using Carowinds.Passdown.Domain.Catalog;
using Carowinds.Passdown.Infrastructure.Retrieval.Http;

namespace Carowinds.Passdown.Infrastructure.Retrieval.Sources;

/// <summary>
/// Phase 41B (owner-approved 2026-12-11; docs/phase41b-season-pass-named-options.md): the renewal price
/// of each verified Season Pass, read from the official checkout the Memberships &amp; Season Passes page
/// links it to. The page itself stopped publishing some renewal prices (Gold), while the checkout
/// (<c>cf-ca.buy.sixflags.com</c> package page) still sells "Regular - Renewal" next to "Regular - New".
///
/// One anonymous <c>POST .../api/request/getmerchantpackagelist</c> per checkout keyword (about 3.5 KB;
/// the same accesso API host, storefront headers and request shape the dated sources use; no cart,
/// session or sign-in). Nothing from the response is stored except the renewal price itself.
///
/// The renewal is taken only when exactly one Season Pass package of the same season year lists the
/// keyword, its single "New" price equals the new-purchase price the page published, and it has
/// exactly one renewal price. Otherwise nothing is guessed:
/// <list type="bullet">
/// <item>checkout unreachable or not answering for the keyword → the renewal keeps its last verified
/// value (reported separately as "could not be checked at the official checkout");</item>
/// <item>checkout and page disagree (New price, or a renewal price the page also published), or the
/// checkout lists two renewal prices → the renewal keeps its last verified value (partially verified);</item>
/// <item>checkout sells no renewal and the page publishes none → no renewal offer (normal absence rule).</item>
/// </list>
/// A renewal the page published and the checkout confirms (or cannot be checked) stays as the page published it.
/// </summary>
internal static class SeasonPassCheckoutRenewals
{
    public static readonly Uri Endpoint = new("https://ecomm.api.cf.accessoticketing.com/api/request/getmerchantpackagelist");

    /// <summary>The checkout's storefront API request for one keyword — the dated sources' fixed fields with this request type; no cart/session fields.</summary>
    public static string BuildBody(string keyword) =>
        JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["keyword"] = keyword,
            ["request_type"] = "GetMerchantPackageList",
            ["_version"] = "6.33.1",
            ["application_id"] = "1500",
            ["merchant_id"] = "1",
            ["machine_id"] = "500",
            ["agent_id"] = "5",
            ["user_id"] = "5",
            ["device"] = "desktop",
            ["language"] = "en",
            ["request_token"] = Guid.NewGuid().ToString("N").ToUpperInvariant(),
        });

    /// <summary>Applies the checkout renewal check to every candidate, one request per distinct keyword, in page order.</summary>
    public static async Task<PassOfferInterpretation> ApplyAsync(
        PassOfferInterpretation interpretation,
        IRetrievalHttpClient httpClient,
        CancellationToken cancellationToken)
    {
        if (interpretation.CheckoutCandidates.Count == 0)
        {
            return interpretation;
        }

        var products = interpretation.Products.ToList();
        var unconfirmed = interpretation.UnconfirmedProductKeys.ToList();
        var uncheckedRenewals = new List<CatalogProductKey>();
        var warnings = interpretation.Warnings.ToList();
        var answers = new Dictionary<string, CheckoutAnswer>(StringComparer.OrdinalIgnoreCase);

        foreach (var candidate in interpretation.CheckoutCandidates)
        {
            if (!answers.TryGetValue(candidate.Keyword, out var answer))
            {
                answer = await AskAsync(httpClient, candidate.Keyword, cancellationToken).ConfigureAwait(false);
                answers[candidate.Keyword] = answer;
            }

            var renewalKey = candidate.Renewal.ToKey();
            var name = candidate.Renewal.DisplayName;

            void Keep(string reason, bool checkoutUnavailable)
            {
                products.RemoveAll(product => product.Key == renewalKey);
                if (!unconfirmed.Contains(renewalKey))
                {
                    unconfirmed.Add(renewalKey);
                }

                if (checkoutUnavailable)
                {
                    uncheckedRenewals.Add(renewalKey);
                }

                warnings.Add($"{name}: {reason}; kept the last verified price.");
            }

            switch (answer)
            {
                case CheckoutAnswer.Unavailable unavailable:
                    if (candidate.PageRenewalAmount is null)
                    {
                        Keep($"the official checkout could not be checked ({unavailable.Reason})", checkoutUnavailable: true);
                    }

                    break;

                case CheckoutAnswer.Priced priced:
                    var package = priced.Packages
                        .Where(p => p.Keywords.Contains(candidate.Keyword, StringComparer.OrdinalIgnoreCase) && p.SeasonYear == candidate.SeasonYear)
                        .ToList();
                    if (package.Count != 1)
                    {
                        if (candidate.PageRenewalAmount is null)
                        {
                            Keep($"the official checkout lists {package.Count} {candidate.SeasonYear} Season Pass packages for {candidate.Keyword}", checkoutUnavailable: true);
                        }

                        break;
                    }

                    var found = package[0];
                    if (found.NewAmounts.Count != 1 || found.NewAmounts[0] != candidate.NewPurchaseAmount)
                    {
                        if (candidate.PageRenewalAmount is null)
                        {
                            Keep("the official checkout's new-purchase price does not match the page", checkoutUnavailable: false);
                        }
                        else
                        {
                            warnings.Add($"{name}: the official checkout's new-purchase price does not match the page; kept the renewal price the page publishes.");
                        }

                        break;
                    }

                    if (found.RenewalAmounts.Count > 1)
                    {
                        Keep("the official checkout lists more than one renewal price", checkoutUnavailable: false);
                        break;
                    }

                    if (found.RenewalAmounts.Count == 0)
                    {
                        break; // no renewal sold: the page's own line (if any) stands; otherwise none.
                    }

                    var renewal = found.RenewalAmounts[0];
                    if (candidate.PageRenewalAmount is { } pageAmount)
                    {
                        if (pageAmount != renewal)
                        {
                            Keep("the page and the official checkout show different renewal prices", checkoutUnavailable: false);
                        }

                        break;
                    }

                    products.Add(new ObservedProduct(
                        Key: renewalKey,
                        DisplayName: name,
                        CurrentPriceAmount: renewal,
                        CurrentDisplayPrice: Display(renewal),
                        ComparisonPriceAmount: null,
                        PriceQualifier: null,
                        DateSpecific: false,
                        ApplicableDate: null));
                    break;
            }
        }

        return interpretation with
        {
            Products = products,
            UnconfirmedProductKeys = unconfirmed,
            Warnings = warnings,
            UncheckedRenewalKeys = uncheckedRenewals,
        };
    }

    /// <summary>"$95", "$95.50" — the page's own style for whole-dollar amounts.</summary>
    internal static string Display(decimal amount) =>
        amount == decimal.Truncate(amount)
            ? "$" + amount.ToString("0", CultureInfo.InvariantCulture)
            : "$" + amount.ToString("0.00", CultureInfo.InvariantCulture);

    private static async Task<CheckoutAnswer> AskAsync(IRetrievalHttpClient httpClient, string keyword, CancellationToken cancellationToken)
    {
        RetrievalHttpResponse response;
        try
        {
            response = await httpClient
                .PostJsonAsync(Endpoint, BuildBody(keyword), AccessoKeywordCalendarRequest.Headers, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new CheckoutAnswer.Unavailable(ex.GetType().Name);
        }

        if (!response.IsSuccessStatusCode)
        {
            return new CheckoutAnswer.Unavailable($"HTTP {(int)response.StatusCode}");
        }

        return Parse(response.Body);
    }

    /// <summary>Reads the checkout answer; anything not in the expected shape is <see cref="CheckoutAnswer.Unavailable"/>, never a partial guess.</summary>
    internal static CheckoutAnswer Parse(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            if (!document.RootElement.TryGetProperty("SERVICE", out var service) || service.ValueKind != JsonValueKind.Object)
            {
                return new CheckoutAnswer.Unavailable("unexpected response");
            }

            if (Text(service, "status") != "OK")
            {
                return new CheckoutAnswer.Unavailable(Text(service, "error_msg") ?? "not answered");
            }

            var packages = new List<CheckoutPackage>();
            if (service.TryGetProperty("PS", out var ps) && ps.ValueKind == JsonValueKind.Object && ps.TryGetProperty("P", out var p))
            {
                foreach (var package in Items(p))
                {
                    if (Text(package, "season_pass_flag") != "1" ||
                        !int.TryParse(Text(package, "season_pass_year"), NumberStyles.None, CultureInfo.InvariantCulture, out var year))
                    {
                        continue;
                    }

                    var keywords = (Text(package, "keyword") ?? string.Empty)
                        .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                    var newAmounts = new HashSet<decimal>();
                    var renewalAmounts = new HashSet<decimal>();
                    var unreadable = false;
                    foreach (var customerType in package.TryGetProperty("CT", out var ct) ? Items(ct) : [])
                    {
                        if (Text(customerType, "active") != "1")
                        {
                            continue;
                        }

                        if (!decimal.TryParse(Text(customerType, "retail_amount"), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount) || amount <= 0)
                        {
                            unreadable = true;
                            continue;
                        }

                        switch (Text(customerType, "renewal_flag"))
                        {
                            case "1":
                                renewalAmounts.Add(amount);
                                break;
                            case "0":
                                newAmounts.Add(amount);
                                break;
                            default:
                                unreadable = true;
                                break;
                        }
                    }

                    if (unreadable)
                    {
                        return new CheckoutAnswer.Unavailable("a price could not be read");
                    }

                    packages.Add(new CheckoutPackage(keywords, year, newAmounts.Order().ToList(), renewalAmounts.Order().ToList()));
                }
            }

            return new CheckoutAnswer.Priced(packages);
        }
        catch (JsonException)
        {
            return new CheckoutAnswer.Unavailable("unreadable response");
        }
    }

    private static IEnumerable<JsonElement> Items(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Array => element.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object).ToList(),
        JsonValueKind.Object => [element],
        _ => [],
    };

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    internal abstract record CheckoutAnswer
    {
        public sealed record Priced(IReadOnlyList<CheckoutPackage> Packages) : CheckoutAnswer;

        public sealed record Unavailable(string Reason) : CheckoutAnswer;
    }

    internal sealed record CheckoutPackage(IReadOnlyList<string> Keywords, int SeasonYear, IReadOnlyList<decimal> NewAmounts, IReadOnlyList<decimal> RenewalAmounts);
}
