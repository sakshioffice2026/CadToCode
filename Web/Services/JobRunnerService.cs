using System.Security.Cryptography;
using System.Text.Json;
using CadToCode.Business.Geometry;
using CadToCode.Business.History;
using CadToCode.Business.Interfaces;
using CadToCode.Business.Jobs;
using CadToCode.Business.Operations;
using CadToCode.Database.Entities;
using CadToCode.Database.Enums;
using CadToCode.Models.Dtos;
using CadToCode.Repositories.Interfaces;

namespace Web.Services;

/// <summary>
/// Runs queued operations one at a time. Every run ends sealed in the hash chain,
/// whether it finished, failed, timed out or was cancelled.
/// </summary>
public sealed class JobRunnerService : BackgroundService
{
    private static readonly TimeSpan RunTimeout = TimeSpan.FromMinutes(5);
    private static readonly SemaphoreSlim ChainLock = new(1, 1);

    private readonly IJobQueue _queue;
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<JobRunnerService> _logger;

    public JobRunnerService(IJobQueue queue, IServiceScopeFactory scopes, ILogger<JobRunnerService> logger)
    {
        _queue = queue;
        _scopes = scopes;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            int runId;
            try
            {
                runId = await _queue.DequeueAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            try
            {
                await ProcessAsync(runId, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Run {RunId} could not be processed.", runId);
            }
            finally
            {
                _queue.EndRun(runId);
            }
        }
    }

    private async Task ProcessAsync(int runId, CancellationToken hostToken)
    {
        using var scope = _scopes.CreateScope();
        var services = scope.ServiceProvider;
        var unitOfWork = services.GetRequiredService<IUnitOfWork>();

        var run = await unitOfWork.OperationRuns.GetForRunnerAsync(runId, hostToken);
        if (run is null || run.Status != OperationRunStatuses.Queued)
        {
            return;
        }

        if (_queue.IsCancelRequested(runId))
        {
            await FinishAsync(services, unitOfWork, run, OperationRunStatuses.Cancelled, "Cancelled before it started.");
            return;
        }

        var token = _queue.BeginRun(runId, RunTimeout, hostToken);

        run.Status = OperationRunStatuses.Running;
        run.StartedAt = DateTime.UtcNow;
        unitOfWork.OperationRuns.Update(run);
        await unitOfWork.SaveChangesAsync(hostToken);

        try
        {
            var outcome = await RunOperationAsync(services, run, token);
            var result = outcome.Result;

            if (result.Success && outcome.OutputBytes is { Length: > 0 } && !string.IsNullOrWhiteSpace(outcome.OutputFileName))
            {
                var storage = services.GetRequiredService<IFileStorageService>();
                run.OutputSha256 = Convert.ToHexString(SHA256.HashData(outcome.OutputBytes)).ToLowerInvariant();

                using var buffer = new MemoryStream(outcome.OutputBytes);
                run.OutputFilePath = await storage.SaveAsync(buffer, outcome.OutputFileName!, token);
            }

            run.TrustLevel = result.IsVerified && run.FileRecord?.TrustLevel == TrustLevel.Verified
                ? TrustLevel.Verified
                : TrustLevel.Unverified;
            run.ResultJson = JsonSerializer.Serialize(result);

            await FinishAsync(
                services,
                unitOfWork,
                run,
                result.Success ? OperationRunStatuses.Done : OperationRunStatuses.Failed,
                result.Success ? null : result.ErrorMessage ?? "The operation failed.");
        }
        catch (OperationCanceledException) when (!hostToken.IsCancellationRequested)
        {
            var cancelled = _queue.IsCancelRequested(runId);
            await FinishAsync(
                services,
                unitOfWork,
                run,
                cancelled ? OperationRunStatuses.Cancelled : OperationRunStatuses.Failed,
                cancelled ? "Cancelled by the user." : "The operation took too long and was stopped.");
        }
        catch (OperationCanceledException)
        {
            await FinishAsync(services, unitOfWork, run, OperationRunStatuses.Failed, "The service stopped before the run finished.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Operation {Operation} failed for run {RunId}.", run.Operation, runId);
            await FinishAsync(services, unitOfWork, run, OperationRunStatuses.Failed, "The operation failed unexpectedly.");
        }
    }

    private static async Task<OperationOutcome> RunOperationAsync(IServiceProvider services, OperationRun run, CancellationToken token)
    {
        var registry = services.GetRequiredService<IOperationRegistry>();
        var operation = registry.Find(run.Operation);
        if (operation is null)
        {
            return OperationOutcome.Failed("Unknown operation.");
        }

        var file = run.FileRecord;
        if (file is null)
        {
            return OperationOutcome.Failed("The file for this run no longer exists.");
        }

        var units = services.GetRequiredService<IUnitResolver>();

        // Images carry a scale in millimetres per pixel. Vector files carry a unit.
        // The scale factor saved for vector files is kept on the record but is not applied to geometry here.
        double millimetersPerUnit = 0;
        if (file.Kind == FileKind.Image)
        {
            millimetersPerUnit = file.ScaleFactor is > 0 ? (double)file.ScaleFactor.Value : 0;
        }
        else if (file.ConfirmedUnit is not null)
        {
            units.TryGetMillimetersPerUnit(file.ConfirmedUnit, out millimetersPerUnit);
        }

        CadDocument? document = null;
        if (file.Kind == FileKind.Dxf && millimetersPerUnit > 0)
        {
            var storage = services.GetRequiredService<IFileStorageService>();
            var stream = await storage.OpenReadAsync(file.StoredFilePath, token);
            if (stream is null)
            {
                return OperationOutcome.Failed("The stored file could not be found.");
            }

            await using (stream)
            {
                var reader = new DxfDocumentReader(services.GetRequiredService<IDxfCompatibilityService>());
                document = await reader.ReadAsync(stream, millimetersPerUnit, token);
            }
        }

        var context = new OperationContext(file, BuildRequest(run))
        {
            MillimetersPerUnit = millimetersPerUnit,
            Document = document
        };

        var error = registry.CheckRequest(operation, context);
        if (error is not null)
        {
            return OperationOutcome.Failed(error);
        }

        return await operation.ExecuteAsync(context, token);
    }

    private static OperationRequestDto BuildRequest(OperationRun run)
    {
        var request = new OperationRequestDto
        {
            FileId = run.FileRecordId,
            Operation = run.Operation
        };

        try
        {
            var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(run.ParametersJson);
            if (parsed is not null)
            {
                request.Parameters = new Dictionary<string, string>(parsed, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch (JsonException)
        {
            // Bad parameters are treated as none. Required inputs are then reported by the registry.
        }

        return request;
    }

    private static async Task FinishAsync(
        IServiceProvider services,
        IUnitOfWork unitOfWork,
        OperationRun run,
        string status,
        string? error)
    {
        run.Status = status;
        run.ErrorMessage = error is { Length: > 1000 } ? error[..1000] : error;

        var chain = services.GetRequiredService<IHashChainService>();

        await ChainLock.WaitAsync(CancellationToken.None);
        try
        {
            var last = await unitOfWork.OperationRuns.GetLastSealedAsync(CancellationToken.None);
            chain.Seal(run, last?.EntryHash ?? OperationRunStatuses.GenesisHash);

            unitOfWork.OperationRuns.Update(run);
            await unitOfWork.SaveChangesAsync(CancellationToken.None);
        }
        finally
        {
            ChainLock.Release();
        }
    }
}
