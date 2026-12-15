using Microsoft.AspNetCore.Diagnostics;
using MtgDecks.Application.Cards;

namespace MtgDecks.Api;

/// <summary>Scryfall fora do ar vira 503 em ProblemDetails, com Retry-After, em qualquer rota.</summary>
internal sealed class CardCatalogUnavailableHandler(IProblemDetailsService problemDetails) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is not CardCatalogUnavailableException)
        {
            return false;
        }

        httpContext.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        httpContext.Response.Headers.RetryAfter = "30";
        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails =
            {
                Status = StatusCodes.Status503ServiceUnavailable,
                Title = "Dados de cartas indisponíveis.",
                Detail = exception.Message,
            },
        });
    }
}
