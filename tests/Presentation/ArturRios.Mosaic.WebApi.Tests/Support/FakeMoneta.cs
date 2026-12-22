using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;

namespace ArturRios.Mosaic.WebApi.Tests.Support;

/// <summary>
///     A stand-in for Moneta's App API, put in place of the Moneta client's transport: it answers each call as Moneta's
///     <c>DataOutput</c> envelope does, with an answer per call that a test may replace, and remembers the calls it got.
///     Nothing reaches Moneta.
/// </summary>
public sealed class FakeMoneta : HttpMessageHandler
{
    public const string BaseUrl = "https://moneta.test/";

    public const string Products = "GET /products";
    public const string Checkouts = "POST /checkouts";
    public const string Change = "POST /subscriptions/{id}/change";
    public const string Cancel = "POST /subscriptions/{id}/cancel";
    public const string Subscription = "GET /subscriptions/{id}";
    public const string SessionLinks = "POST /customers/{id}/session-links";

    public const string CheckoutId = "chk_functional_tests";
    public const string CheckoutUrl = "https://moneta.test/checkout/chk_functional_tests";
    public const string SessionUrl = "https://moneta.test/customer/session/sl_functional_tests_secret";

    private const string ApiRoot = "/api/v1";

    private static readonly JsonSerializerOptions s_json = new(JsonSerializerDefaults.Web);

    private readonly ConcurrentDictionary<string, Func<string, (HttpStatusCode, string)>> _answers = new();

    /// <summary>The functional tests' price map: each plan's monthly and yearly price.</summary>
    public static string PriceIds =>
        string.Join(',', new[] { "sync", "syncplus", "syncpro" }
            .Select(code => $"{code}:{PriceId(code, "monthly")}:{PriceId(code, "yearly")}"));

    /// <summary>The catalogue's amounts, in minor units, per plan code: monthly and yearly, in USD and BRL.</summary>
    public static IReadOnlyDictionary<string, (long Usd, long Brl)[]> Amounts { get; } =
        new Dictionary<string, (long, long)[]>
        {
            ["sync"] = [(300, 1490), (3000, 14900)],
            ["syncplus"] = [(800, 3990), (8000, 39900)],
            ["syncpro"] = [(1500, 7490), (15000, 74900)]
        };

    /// <summary>Each call as <c>METHOD /path</c>, the path under <c>/api/v1</c> with its real ids, in order.</summary>
    public ConcurrentQueue<string> Calls { get; } = new();

    /// <summary>Each call as <c>METHOD /path</c> with its body.</summary>
    public ConcurrentQueue<(string Call, string? Body)> Sent { get; } = new();

    public string? LastAuthorization { get; private set; }

    /// <summary>The address the last call was sent to, scheme, host and port included.</summary>
    public Uri? LastAddress { get; private set; }

    public static string PriceId(string code, string cycle) => $"price_functional_{code}_{cycle}";

    /// <summary>Answers <paramref name="template" /> with <paramref name="status" /> and <paramref name="data" /> from now on.</summary>
    public void Answer(string template, HttpStatusCode status, object? data) =>
        _answers[template] = _ => (status, Envelope(true, data, null));

    /// <summary>Refuses <paramref name="template" /> with <paramref name="status" /> and Moneta's <paramref name="code" />.</summary>
    public void Refuse(string template, string code, HttpStatusCode status = HttpStatusCode.Conflict) =>
        _answers[template] = _ => (status, Envelope(false, null, code));

    /// <summary>Answers <paramref name="template" /> as a Moneta that is down.</summary>
    public void Unavailable(string template) =>
        _answers[template] = _ => (HttpStatusCode.ServiceUnavailable, Envelope(false, null, "unavailable"));

    /// <summary>Answers a subscription read with the state <paramref name="state" />.</summary>
    public void SubscriptionIs(string state) =>
        _answers[Subscription] = id => (HttpStatusCode.OK,
            Envelope(true, new { id, state, quantity = 1 }, null));

    /// <summary>The calls whose template is <paramref name="template" />.</summary>
    public IReadOnlyList<(string Call, string? Body)> CallsTo(string template) =>
        [.. Sent.Where(sent => TemplateOf(sent.Call).Template == template)];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        LastAuthorization = request.Headers.Authorization?.ToString();
        LastAddress = request.RequestUri;
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        var path = request.RequestUri!.AbsolutePath;
        var call = $"{request.Method} {(path.StartsWith(ApiRoot, StringComparison.Ordinal) ? path[ApiRoot.Length..] : path)}";
        Calls.Enqueue(call);
        Sent.Enqueue((call, body));

        var (template, id) = TemplateOf(call);
        var (status, text) = _answers.TryGetValue(template, out var answer) ? answer(id) : Default(template, id);

        return new HttpResponseMessage(status) { Content = new StringContent(text) };
    }

    private static (string Template, string Id) TemplateOf(string call)
    {
        var parts = call.Split(' ', 2);
        var segments = parts[1].Split('/');

        for (var index = 1; index < segments.Length - 1; index++)
        {
            if (segments[index] is "subscriptions" or "customers")
            {
                var id = Uri.UnescapeDataString(segments[index + 1]);
                segments[index + 1] = "{id}";

                return ($"{parts[0]} {string.Join('/', segments)}", id);
            }
        }

        return (call, string.Empty);
    }

    private static (HttpStatusCode, string) Default(string template, string id) => template switch
    {
        Products => (HttpStatusCode.OK, Envelope(true, Catalogue(), null)),
        Checkouts => (HttpStatusCode.Created, Envelope(true,
            new { id = CheckoutId, url = CheckoutUrl, state = "Open", expiresAt = DateTimeOffset.UtcNow.AddHours(1) },
            null)),
        Change or Cancel => (HttpStatusCode.OK, Envelope(true, new { id, state = "Active", quantity = 1 }, null)),
        Subscription => (HttpStatusCode.OK, Envelope(true, new { id, state = "Canceled", quantity = 1 }, null)),
        SessionLinks => (HttpStatusCode.Created,
            Envelope(true, new { url = SessionUrl, expiresAt = DateTimeOffset.UtcNow.AddMinutes(5) }, null)),
        _ => (HttpStatusCode.NotFound, Envelope(false, null, "not-found"))
    };

    private static object Catalogue() =>
        Amounts.Select(plan => new
        {
            id = $"prod_functional_{plan.Key}",
            prices = new[] { ("monthly", plan.Value[0]), ("yearly", plan.Value[1]) }.Select(price => new
            {
                id = PriceId(plan.Key, price.Item1),
                amounts = new[]
                {
                    new { currency = "USD", amount = price.Item2.Usd }, new { currency = "BRL", amount = price.Item2.Brl }
                }
            })
        });

    private static string Envelope(bool success, object? data, string? error) =>
        JsonSerializer.Serialize(new { success, errors = error is null ? Array.Empty<string>() : [error], data }, s_json);
}
