using System.Net;
using System.Text;

namespace MtgDecks.Api.Tests.Scryfall;

/// <summary>Responde às chamadas da Scryfall com as fixtures gravadas e guarda as requisições para os asserts.</summary>
internal sealed class FakeScryfallHandler(Func<HttpRequestMessage, string?, HttpResponseMessage> respond) : HttpMessageHandler
{
    public List<(HttpRequestMessage Request, string? Body)> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        lock (Requests)
        {
            Requests.Add((request, body));
        }
        return respond(request, body);
    }

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Fixture(string name, HttpStatusCode status = HttpStatusCode.OK) =>
        Json(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "scryfall", name)), status);
}
