using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// The request body ceilings. Kestrel refuses a body past <see cref="Default"/> with a 413 on every
/// endpoint that declares none; an endpoint whose largest payload is bigger declares its own through
/// <see cref="WithBodyLimit{TBuilder}"/>, and the routing middleware applies it before the body is read.
/// </summary>
public static class RequestBodyLimits
{
    /// <summary>Every endpoint's ceiling unless it declares one: far above any JSON body a page sends.</summary>
    public const long Default = 1024 * 1024;

    /// <summary>A chapter's text and an import's re-split, which can carry a whole imported story.
    /// Kestrel's own default, so these keep the ceiling they had.</summary>
    public const long ChapterText = 30_000_000;

    /// <summary>Room past an upload's file cap for the multipart boundaries and part headers.</summary>
    public const long MultipartOverhead = 64 * 1024;

    public static TBuilder WithBodyLimit<TBuilder>(this TBuilder builder, long bytes)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(new RequestSizeLimitAttribute(bytes));

    /// <summary>
    /// Refuses a body whose declared length is past its endpoint's ceiling with a 413 whose detail
    /// names the limit, before anything reads it, so the WASM client can show the writer what to cut.
    /// A body sent with no length still meets Kestrel's own 413, which has none.
    /// </summary>
    public static IApplicationBuilder UseBodyLimitRefusal(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            long? limit = context.GetEndpoint()?.Metadata.GetMetadata<IRequestSizeLimitMetadata>() is { } declared
                ? declared.MaxRequestBodySize
                : Default;
            if (context.Request.ContentLength > limit)
            {
                await Results.Problem(
                    detail: $"This is more than the site takes in one request: at most {limit / (1024 * 1024)} MB.",
                    statusCode: StatusCodes.Status413PayloadTooLarge).ExecuteAsync(context);
                return;
            }
            await next(context);
        });
}
