
using System.Security.Cryptography;
using System.Text.Json;
using CadToCode.Business.Conversion;
using CadToCode.Business.Geometry;
using CadToCode.Business.History;
using CadToCode.Business.Interfaces;
using CadToCode.Business.Jobs;
using CadToCode.Business.Operations;
using CadToCode.Database.Entities;
using CadToCode.Database.Enums;
using CadToCode.Models.Dtos;
using CadToCode.Models.Enums;
using CadToCode.Repositories.Interfaces;

namespace Web.Services;

/// <summary>
/// Runs queued operations and conversions one at a time. Every run ends sealed in the hash chain,
/// whether it finished, failed, timed out or was cancelled.
/// </summary>
public sealed class JobRunnerService : BackgroundService
{
    private static readonly TimeSpan RunTimeout = TimeSpan.FromMinutes(5);
    private static readonly SemaphoreSlim ChainLock = new(1, 1);

    private readonly IJobQueue _queue;
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<JobRunnerService> _logger;

    public JobRunnerService(
        IJobQueue queue,
        IServiceScopeFactory scopes,
        ILogger<JobRunnerService> logger)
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
        await using var scope = _scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var unitOfWork = services.GetRequiredService<IUnitOfWork>();

        var run = await unitOfWork.OperationRuns.GetForRunnerAsync(runId, hostToken);

        if (run is null || run.Status != OperationRunStatuses.Queued)
        {
            return;
        }

        if (_queue.IsCancelRequested(runId))
        {
            await FinishAsync(
                services,
                unitOfWork,
                run,
                OperationRunStatuses.Cancelled,
                "Cancelled before it started.");

            return;
        }

        var token = _queue.BeginRun(runId, RunTimeout, hostToken);

        run.Status = OperationRunStatuses.Running;
        run.StartedAt = DateTime.UtcNow;

        unitOfWork.OperationRuns.Update(run);
        await unitOfWork.SaveChangesAsync(hostToken);

        try
        {
            var outcome = string.Equals(
                    run.Operation,
                    "conversion",
                    StringComparison.OrdinalIgnoreCase)
                ? await RunConversionAsync(services, run, token)
                : await RunOperationAsync(services, run, token);

            var result = outcome.Result;

            if (result.Success &&
                outcome.OutputBytes is { Length: > 0 } &&
                !string.IsNullOrWhiteSpace(outcome.OutputFileName))
            {
                var storage = services.GetRequiredService<IFileStorageService>();

                run.OutputSha256 = Convert.ToHexString(
                    SHA256.HashData(outcome.OutputBytes)).ToLowerInvariant();

                using var buffer = new MemoryStream(outcome.OutputBytes);

                run.OutputFilePath = await storage.SaveAsync(
                    buffer,
                    outcome.OutputFileName!,
                    token);
            }

            run.TrustLevel =
                result.IsVerified &&
                (result.LossReport?.IsEquivalent ?? true) &&
                run.FileRecord?.TrustLevel == TrustLevel.Verified
                    ? TrustLevel.Verified
                    : TrustLevel.Unverified;

            run.ResultJson = JsonSerializer.Serialize(result);

            await FinishAsync(
                services,
                unitOfWork,
                run,
                result.Success
                    ? OperationRunStatuses.Done
                    : OperationRunStatuses.Failed,
                result.Success
                    ? null
                    : result.ErrorMessage ?? "The run failed.");
        }
        catch (OperationCanceledException) when (!hostToken.IsCancellationRequested)
        {
            var cancelled = _queue.IsCancelRequested(runId);

            await FinishAsync(
                services,
                unitOfWork,
                run,
                cancelled
                    ? OperationRunStatuses.Cancelled
                    : OperationRunStatuses.Failed,
                cancelled
                    ? "Cancelled by the user."
                    : "The operation took too long and was stopped.");
        }
        catch (OperationCanceledException)
        {
            await FinishAsync(
                services,
                unitOfWork,
                run,
                OperationRunStatuses.Failed,
                "The service stopped before the run finished.");
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Run {RunId} ({Operation}) failed.",
                runId,
                run.Operation);

            await FinishAsync(
                services,
                unitOfWork,
                run,
                OperationRunStatuses.Failed,
                "The run failed unexpectedly.");
        }
    }

    private static async Task<OperationOutcome> RunConversionAsync(
        IServiceProvider services,
        OperationRun run,
        CancellationToken token)
    {
        var file = run.FileRecord;

        if (file is null)
        {
            return OperationOutcome.Failed(
                "The file for this conversion no longer exists.");
        }

        var parameters = ReadParameters(run.ParametersJson);

        if (!parameters.TryGetValue("targetFormat", out var targetText) ||
            !Enum.TryParse<TargetFormat>(targetText, true, out var target) ||
            !Enum.IsDefined(target))
        {
            return OperationOutcome.Failed(
                "The requested output format is invalid.");
        }

        var units = services.GetRequiredService<IUnitResolver>();
        double millimetersPerUnit = 0;

        if (file.Kind == FileKind.Image)
        {
            millimetersPerUnit = file.ScaleFactor is > 0
                ? (double)file.ScaleFactor.Value
                : 0;
        }
        else if (!string.IsNullOrWhiteSpace(file.ConfirmedUnit))
        {
            units.TryGetMillimetersPerUnit(
                file.ConfirmedUnit,
                out millimetersPerUnit);
        }

        var context = new ConversionContext(file, target)
        {
            MillimetersPerUnit = millimetersPerUnit,
            Parameters = parameters
        };

        var registry = services.GetRequiredService<IConverterRegistry>();
        var validationError = registry.CheckRequest(context);

        if (validationError is not null)
        {
            return OperationOutcome.Failed(validationError);
        }

        var converter = registry.Find(file.Kind, target);

        if (converter is null)
        {
            return OperationOutcome.Failed(
                "The requested conversion is not available.");
        }

        var conversion = await converter.ConvertAsync(context, token);

        if (!conversion.Success)
        {
            return OperationOutcome.Failed(
                conversion.ErrorMessage ?? "The conversion failed.");
        }

        if (conversion.OutputBytes is not { Length: > 0 } ||
            string.IsNullOrWhiteSpace(conversion.OutputFileName))
        {
            return OperationOutcome.Failed(
                "The converter did not produce a valid output file.");
        }

        var warnings = conversion.Warnings
            .Where(warning => !string.IsNullOrWhiteSpace(warning))
            .ToList();

        if (conversion.ScaleErrorPercent.HasValue)
        {
            warnings.Add(
                $"Estimated image scale error: {conversion.ScaleErrorPercent.Value:0.####}%.");
        }

        LossReport lossReport;

        if (file.Kind == FileKind.Dxf && target.IsDxf())
        {
            var verification = await VerifyDxfOutputAsync(
                services,
                file.StoredFilePath,
                conversion.OutputBytes,
                millimetersPerUnit,
                token);

            var additionalWarnings = new List<string>(warnings);

            if (!verification.Success &&
                !string.IsNullOrWhiteSpace(verification.ErrorMessage))
            {
                additionalWarnings.Add(
                    $"Independent verification could not be completed: {verification.ErrorMessage}");
            }

            lossReport = LossReport.FromVerification(
                verification,
                additionalWarnings);
        }
        else
        {
            warnings.Add(
                "Independent geometric verification is not available for this source and output format.");

            lossReport = LossReport.Unverified(
                0,
                0,
                warnings,
                conversion.ScaleErrorPercent);
        }

        var result = new OperationResultDto
        {
            Success = true,
            Operation = "conversion",
            FileId = file.Id,

            // Verification means the independent comparison completed.
            // Equivalence is represented separately in LossReport.
            IsVerified = lossReport.IsVerified,

            Warnings = lossReport.Warnings.ToList(),

            LossReport = MapLossReport(lossReport),

            Columns = new List<string>
            {
                "Output format",
                "Output file"
            },

            Rows = new List<List<string>>
            {
                new()
                {
                    target.Label(),
                    conversion.OutputFileName
                }
            },

            Checks = new List<OperationCheckDto>
            {
                new()
                {
                    Name = "Conversion",
                    Passed = true,
                    Detail = $"Output generated as {target.Label()}."
                },
                new()
                {
                    Name = "Geometric verification",
                    Passed = lossReport.IsVerified && lossReport.IsEquivalent,
                    Detail = lossReport.Summary
                }
            }
        };

        return new OperationOutcome
        {
            Result = result,
            OutputFileName = conversion.OutputFileName,
            OutputBytes = conversion.OutputBytes
        };
    }

    private static async Task<ConversionVerificationResult> VerifyDxfOutputAsync(
        IServiceProvider services,
        string sourceFilePath,
        byte[] outputBytes,
        double millimetersPerUnit,
        CancellationToken token)
    {
        try
        {
            var storage = services.GetRequiredService<IFileStorageService>();

            var sourceStream = await storage.OpenReadAsync(
                sourceFilePath,
                token);

            if (sourceStream is null)
            {
                return ConversionVerificationResult.Failed(
                    "The original source file could not be opened.");
            }

            await using (sourceStream)
            await using (var outputStream = new MemoryStream(outputBytes, writable: false))
            {
                var reader = new DxfDocumentReader(
                    services.GetRequiredService<IDxfCompatibilityService>());

                var verifier = new ConversionVerifier(reader);

                return await verifier.VerifyAsync(
                    sourceStream,
                    outputStream,
                    millimetersPerUnit,
                    cancellationToken: token);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return ConversionVerificationResult.Failed(
                $"The independent verification process failed: {ex.Message}");
        }
    }

    private static ConversionLossReportDto MapLossReport(
        LossReport lossReport)
    {
        return new ConversionLossReportDto
        {
            IsVerified = lossReport.IsVerified,
            IsEquivalent = lossReport.IsEquivalent,
            SourceEntityCount = lossReport.SourceEntityCount,
            OutputEntityCount = lossReport.OutputEntityCount,
            MaximumDeviationMillimeters =
                lossReport.MaximumDeviationMillimeters,
            ToleranceMillimeters = lossReport.ToleranceMillimeters,
            ScaleErrorPercent = lossReport.ScaleErrorPercent,
            Warnings = lossReport.Warnings.ToList(),
            UnsupportedFeatures = lossReport.UnsupportedFeatures.ToList()
        };
    }

    private static async Task<OperationOutcome> RunOperationAsync(
        IServiceProvider services,
        OperationRun run,
        CancellationToken token)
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
            return OperationOutcome.Failed(
                "The file for this run no longer exists.");
        }

        var units = services.GetRequiredService<IUnitResolver>();

        // Images carry a scale in millimetres per pixel. Vector files carry a unit.
        // The scale factor saved for vector files is not applied to geometry here.
        double millimetersPerUnit = 0;

        if (file.Kind == FileKind.Image)
        {
            millimetersPerUnit = file.ScaleFactor is > 0
                ? (double)file.ScaleFactor.Value
                : 0;
        }
        else if (file.ConfirmedUnit is not null)
        {
            units.TryGetMillimetersPerUnit(
                file.ConfirmedUnit,
                out millimetersPerUnit);
        }

        CadDocument? document = null;

        if (file.Kind == FileKind.Dxf && millimetersPerUnit > 0)
        {
            var storage = services.GetRequiredService<IFileStorageService>();

            var stream = await storage.OpenReadAsync(
                file.StoredFilePath,
                token);

            if (stream is null)
            {
                return OperationOutcome.Failed(
                    "The stored file could not be found.");
            }

            await using (stream)
            {
                var reader = new DxfDocumentReader(
                    services.GetRequiredService<IDxfCompatibilityService>());

                document = await reader.ReadAsync(
                    stream,
                    millimetersPerUnit,
                    token);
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

        request.Parameters = ReadParameters(run.ParametersJson);

        return request;
    }

    private static Dictionary<string, string> ReadParameters(string? json)
    {
        try
        {
            var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(
                json ?? "{}");

            return parsed is null
                ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(
                    parsed,
                    StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return new Dictionary<string, string>(
                StringComparer.OrdinalIgnoreCase);
        }
    }

    private static async Task FinishAsync(
        IServiceProvider services,
        IUnitOfWork unitOfWork,
        OperationRun run,
        string status,
        string? error)
    {
        run.Status = status;
        run.ErrorMessage = error is { Length: > 1000 }
            ? error[..1000]
            : error;

        var chain = services.GetRequiredService<IHashChainService>();

        await ChainLock.WaitAsync(CancellationToken.None);

        try
        {
            var last = await unitOfWork.OperationRuns.GetLastSealedAsync(
                CancellationToken.None);

            chain.Seal(
                run,
                last?.EntryHash ?? OperationRunStatuses.GenesisHash);

            unitOfWork.OperationRuns.Update(run);

            await unitOfWork.SaveChangesAsync(CancellationToken.None);
        }
        finally
        {
            ChainLock.Release();
        }
    }
}
