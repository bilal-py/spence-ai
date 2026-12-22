using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using HttpJsonOptions = Microsoft.AspNetCore.Http.Json.JsonOptions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using SpenceAI.Application;
using SpenceAI.Application.Analytics;
using SpenceAI.Application.Imports;
using SpenceAI.Application.Settings;

namespace SpenceAI.WebApi.Endpoints;

public record InsightRequest(DateOnly From, DateOnly To);

/// <summary>Imports, analytics, insights and settings.</summary>
public static class AppEndpoints
{
    public static void MapAppEndpoints(this IEndpointRouteBuilder app)
    {
        var imports = app.MapGroup("/api/imports").WithTags("Imports");
        imports.MapPost("/", Upload).DisableAntiforgery();
        imports.MapGet("/", (ImportService s, CancellationToken ct) => s.ListAsync(ct));
        imports.MapGet("/{id:guid}", (Guid id, ImportService s, CancellationToken ct) => s.GetAsync(id, ct));
        imports.MapPost("/{id:guid}/commit", (Guid id, CommitImportRequest req, ImportService s, CancellationToken ct) => s.CommitAsync(id, req, ct));
        imports.MapDelete("/{id:guid}", async (Guid id, ImportService s, CancellationToken ct) =>
        {
            await s.DiscardAsync(id, ct);
            return Results.NoContent();
        });

        app.MapGet("/api/analytics/overview", (DateOnly from, DateOnly to, AnalyticsService s, CancellationToken ct) => s.GetOverviewAsync(from, to, ct))
            .WithTags("Analytics");
        app.MapPost("/api/insights", (InsightRequest req, InsightService s, CancellationToken ct) => s.GenerateAsync(req.From, req.To, ct))
            .WithTags("Analytics");

        var settings = app.MapGroup("/api/settings").WithTags("Settings");
        settings.MapGet("/", (SettingsService s, CancellationToken ct) => s.GetAsync(ct));
        settings.MapPut("/", (UpdateSettingsRequest req, SettingsService s, CancellationToken ct) => s.UpdateAsync(req, ct));
        settings.MapPost("/test", async (UpdateSettingsRequest req, SettingsService s, CancellationToken ct) =>
            Results.Ok(new { reply = await s.TestAsync(req, ct) }));
        settings.MapGet("/ollama-models", (string url, IChatClientFactory f, CancellationToken ct) => f.ListOllamaModelsAsync(url, ct));
        settings.MapPost("/ai-setup-done", (SettingsService s, CancellationToken ct) => s.MarkAiSetupDoneAsync(ct));

        var local = app.MapGroup("/api/local-ai").WithTags("Settings");
        local.MapGet("/status", LocalAiStatus);
        local.MapPost("/pull", PullModel);
    }

    /// <summary>Is Ollama running, what's installed, and which model suits this computer.</summary>
    private static async Task<LocalAiStatus> LocalAiStatus(string url, IChatClientFactory f, CancellationToken ct)
    {
        IReadOnlyList<string> installed = [];
        var running = true;
        try
        {
            using var quick = CancellationTokenSource.CreateLinkedTokenSource(ct);
            quick.CancelAfter(TimeSpan.FromSeconds(3));
            installed = await f.ListOllamaModelsAsync(url, quick.Token);
        }
        catch (Exception ex) when (ex is AppException or OperationCanceledException or UriFormatException or InvalidOperationException && !ct.IsCancellationRequested)
        {
            running = false;
        }

        var ram = LocalModels.RamGb();
        return new LocalAiStatus(running, installed, ram, LocalModels.Recommend(ram), LocalModels.All);
    }

    public record PullRequest(string Url, string Model);

    /// <summary>Downloads a model into Ollama. The body is one JSON object per line: progress, then {"done":true} or {"error":"…"}.</summary>
    private static async Task PullModel(PullRequest req, IChatClientFactory f, HttpContext http, IOptions<HttpJsonOptions> jsonOptions, CancellationToken ct)
    {
        if (!LocalModels.IsValidName(req.Model) || !Uri.TryCreate(req.Url, UriKind.Absolute, out _))
        {
            throw new AppException("That isn't a model name Ollama knows, like gemma3:4b.");
        }

        http.Response.ContentType = "application/x-ndjson";
        http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        var json = jsonOptions.Value.SerializerOptions;

        async Task Line(object value)
        {
            await http.Response.WriteAsync(JsonSerializer.Serialize(value, json) + "\n", ct);
            await http.Response.Body.FlushAsync(ct);
        }

        try
        {
            await foreach (var p in f.PullOllamaModelAsync(req.Url, req.Model, ct))
            {
                await Line(p);
            }

            await Line(new { done = true });
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // The status line has gone out, so an error can only travel in the body.
            await Line(new { error = ex is AppException ? ex.Message : $"Ollama couldn't download {req.Model}: {ex.Message}" });
        }
    }

    /// <param name="password">Only for locked PDFs. Used once to read the file, never stored.</param>
    private static async Task<IResult> Upload(IFormFile file, [FromForm] string? password, ImportService imports, CancellationToken ct)
    {
        await using var stream = file.OpenReadStream();
        var batch = await imports.CreateAsync(file.FileName, file.Length, stream, ct, password);
        return Results.Accepted($"/api/imports/{batch.Id}", batch);
    }
}
