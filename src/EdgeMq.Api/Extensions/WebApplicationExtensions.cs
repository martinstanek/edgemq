using System;
using System.Collections.Immutable;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using EdgeMq.Api.Configuration;
using EdgeMq.Api.Handlers;
using EdgeMq.Model;

namespace EdgeMq.Api.Extensions;

public static class WebApplicationExtensions
{
    private const string EdgeApiKeyHeader = "X-Api-Key";

    public static WebApplication UseApiEndpoints(this WebApplication webApplication)
    {
        var api = webApplication.MapGroup("/v1/queues");

        api.MapGet("/", async (
                    [FromServices] IEdgeQueueHandler handler)
                => await handler.GetQueuesAsync())
            .Produces<ImmutableArray<Queue>>();

        api.MapGet("/{name}", async (
                    [FromHeader(Name = EdgeApiKeyHeader)] string? apiKey,
                    [FromRoute] string name,
                    [FromQuery] int batchSize,
                    [FromServices] IEdgeQueueHandler handler)
                => await handler.DequeueAsync(name, apiKey ?? string.Empty, batchSize))
            .Produces<ImmutableArray<QueueRawMessage>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapGet("/{name}/stats", async (
                    [FromRoute] string name,
                    [FromServices] IEdgeQueueHandler handler)
                => await handler.GetMetricsAsync(name))
            .Produces<QueueMetrics>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapGet("/{name}/peek", async (
                    [FromHeader(Name = EdgeApiKeyHeader)] string? apiKey,
                    [FromRoute] string name,
                    [FromQuery] int batchSize,
                    [FromServices] IEdgeQueueHandler handler)
                => await handler.PeekAsync(name, apiKey ?? string.Empty, batchSize))
            .Produces<ImmutableArray<QueueRawMessage>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapPatch("/{name}", async (
                    [FromHeader(Name = EdgeApiKeyHeader)] string? apiKey,
                    [FromRoute] string name,
                    [FromQuery] Guid batchId,
                    [FromServices] IEdgeQueueHandler handler)
                => await handler.AcknowledgeAsync(name, apiKey ?? string.Empty, batchId))
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        api.MapPost("/{name}", async (
                    [FromHeader(Name = EdgeApiKeyHeader)] string? apiKey,
                    [FromRoute] string name,
                    [FromServices] IEdgeQueueHandler handler,
                    HttpRequest request)
                => await handler.EnqueueAsync(request, name, apiKey ?? string.Empty))
            .Produces<QueueEnqueueResult>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return webApplication;
    }

    public static WebApplication UseCorsOrigins(this WebApplication webApplication)
    {
        var origins = webApplication.Services.GetRequiredService<EdgeMqServerConfiguration>().CorsOrigins;

        if (origins.IsEmpty)
        {
            return webApplication;
        }

        webApplication.UseCors(policy =>
        {
            var allowedOrigins = origins.Contains("*")
                ? policy.AllowAnyOrigin()
                : policy.WithOrigins([.. origins]);

            allowedOrigins.AllowAnyMethod().AllowAnyHeader();
        });

        return webApplication;
    }
}