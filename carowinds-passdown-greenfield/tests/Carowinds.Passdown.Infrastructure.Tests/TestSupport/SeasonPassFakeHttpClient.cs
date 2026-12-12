using System.Globalization;
using System.Net;
using System.Text.Json;
using Carowinds.Passdown.Infrastructure.Retrieval.Http;

namespace Carowinds.Passdown.Infrastructure.Tests.TestSupport;

/// <summary>
/// Phase 41B stand-in for the Season Passes source's two kinds of official request: the GET of the
/// Memberships &amp; Season Passes page, and one checkout POST per pass keyword (answered per keyword).
/// No network access. <see cref="OfficialCheckout"/> answers the keywords of both page fixture sets:
/// the December 2026 ("Winter…") keywords from the saved, sanitized checkout fixtures, and the Phase 25
/// ("Fall…") keywords with synthetic answers that agree with that page fixture's own prices, so the
/// Phase 25 tests keep asserting what that page publishes.
/// </summary>
internal sealed class SeasonPassFakeHttpClient(RetrievalHttpResponse page, Func<string, RetrievalHttpResponse>? checkout = null) : IRetrievalHttpClient
{
    private readonly Func<string, RetrievalHttpResponse> _checkout = checkout ?? OfficialCheckout;

    public List<Uri> RequestedUris { get; } = [];

    public List<string> CheckoutKeywords { get; } = [];

    public static SeasonPassFakeHttpClient ForPage(string pageFixture, Func<string, RetrievalHttpResponse>? checkout = null) =>
        new(new RetrievalHttpResponse(HttpStatusCode.OK, "text/html", FixtureFile.ReadText("memberships-and-season-passes/" + pageFixture)), checkout);

    public Task<RetrievalHttpResponse> GetAsync(Uri requestUri, CancellationToken cancellationToken)
    {
        RequestedUris.Add(requestUri);
        return Task.FromResult(page);
    }

    public Task<RetrievalHttpResponse> PostJsonAsync(Uri requestUri, string jsonBody, IReadOnlyDictionary<string, string>? headers, CancellationToken cancellationToken)
    {
        RequestedUris.Add(requestUri);
        using var document = JsonDocument.Parse(jsonBody);
        var keyword = document.RootElement.GetProperty("keyword").GetString()!;
        CheckoutKeywords.Add(keyword);
        return Task.FromResult(_checkout(keyword));
    }

    public static RetrievalHttpResponse Checkout(string fixture) =>
        new(HttpStatusCode.OK, "application/json", FixtureFile.ReadText("season-pass-checkout/" + fixture));

    public static RetrievalHttpResponse NoPackages => Checkout("no-packages.json");

    /// <summary>A synthetic one-package checkout answer for <paramref name="keyword"/>.</summary>
    public static RetrievalHttpResponse SyntheticCheckout(string keyword, string name, decimal newAmount, decimal? renewalAmount, int year = 2027)
    {
        var customerTypes = new List<Dictionary<string, string>>
        {
            new() { ["id"] = "103", ["name"] = "Regular - New", ["active"] = "1", ["renewal_flag"] = "0", ["retail_amount"] = newAmount.ToString("0.00", CultureInfo.InvariantCulture) },
        };
        if (renewalAmount is { } renewal)
        {
            customerTypes.Add(new() { ["id"] = "102", ["name"] = "Regular - Renewal", ["active"] = "1", ["renewal_flag"] = "1", ["retail_amount"] = renewal.ToString("0.00", CultureInfo.InvariantCulture) });
        }

        var body = JsonSerializer.Serialize(new
        {
            SERVICE = new
            {
                status = "OK",
                request_type = "GetMerchantPackageList",
                PS = new
                {
                    P = new Dictionary<string, object>
                    {
                        ["id"] = "90000001",
                        ["name"] = name,
                        ["keyword"] = keyword,
                        ["package_class"] = "Season Pass - New",
                        ["season_pass_flag"] = "1",
                        ["season_pass_year"] = year.ToString(CultureInfo.InvariantCulture),
                        ["CT"] = customerTypes,
                    },
                },
            },
        });
        return new RetrievalHttpResponse(HttpStatusCode.OK, "application/json", body);
    }

    public static RetrievalHttpResponse OfficialCheckout(string keyword) => keyword switch
    {
        "WinterGoldSP2027" => Checkout("gold.json"),
        "WinterPrestigeSP2027" => Checkout("prestige.json"),
        "FallSilverSP2027" => SyntheticCheckout(keyword, "2027 Silver Pass", 79m, renewalAmount: null),
        "FallGoldSP2027" => SyntheticCheckout(keyword, "2027 Gold Pass", 99m, 89m),
        "FallPrestigeSP2027" => SyntheticCheckout(keyword, "2027 Prestige Pass", 249m, 239m),
        _ => NoPackages,
    };
}
