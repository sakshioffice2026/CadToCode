using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CadToCode.Database.Entities;
using CadToCode.Models.Dtos;
using CadToCode.Repositories.Interfaces;

namespace CadToCode.Business.History;

public interface IHashChainService
{
    /// <summary>
    /// Fixes the run into the chain: sets the completion time, the link to the previous entry and the entry hash.
    /// The caller must hold the chain lock and pass the hash of the newest sealed entry (or the genesis hash).
    /// </summary>
    void Seal(OperationRun run, string previousHash);

    /// <summary>Computes the hash an entry should have from its stored fields and its PreviousHash.</summary>
    string Compute(OperationRun run);

    /// <summary>Walks the whole chain and reports the first entry that does not match.</summary>
    Task<ChainIntegrityDto> VerifyAsync(CancellationToken cancellationToken = default);
}

public sealed class HashChainService : IHashChainService
{
    private const int BatchSize = 500;
    private const string TimeFormat = "yyyy-MM-dd'T'HH:mm:ss.ffffff";

    private readonly IUnitOfWork _unitOfWork;

    public HashChainService(IUnitOfWork unitOfWork)
    {
        _unitOfWork = unitOfWork;
    }

    public void Seal(OperationRun run, string previousHash)
    {
        // MySQL keeps microseconds, .NET keeps 100 ns. Truncate so the stored value hashes the same as the computed one.
        var now = DateTime.UtcNow;
        run.CompletedAt = new DateTime(now.Ticks - now.Ticks % 10, DateTimeKind.Utc);
        run.PreviousHash = previousHash;
        run.EntryHash = Compute(run);
    }

    public string Compute(OperationRun run)
    {
        var completed = run.CompletedAt?.ToString(TimeFormat, CultureInfo.InvariantCulture) ?? string.Empty;

        var fields = new[]
        {
            run.PreviousHash,
            run.FileRecordId.ToString(CultureInfo.InvariantCulture),
            run.Operation,
            run.ParametersJson,
            run.ConfirmedUnit ?? string.Empty,
            run.ScaleFactor?.ToString("0.########", CultureInfo.InvariantCulture) ?? string.Empty,
            run.Status,
            ((int)run.TrustLevel).ToString(CultureInfo.InvariantCulture),
            run.OutputSha256 ?? string.Empty,
            run.RunByUserId.ToString(CultureInfo.InvariantCulture),
            completed
        };

        // Each field is length-prefixed so that moving text between two fields changes the hash.
        var builder = new StringBuilder();
        foreach (var field in fields)
        {
            builder.Append(field.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(field).Append('\n');
        }

        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    public async Task<ChainIntegrityDto> VerifyAsync(CancellationToken cancellationToken = default)
    {
        var expectedPrevious = OperationRunStatuses.GenesisHash;
        var afterId = 0;
        var checkedEntries = 0;

        while (true)
        {
            var batch = await _unitOfWork.OperationRuns.GetSealedChainAsync(afterId, BatchSize, cancellationToken);
            if (batch.Count == 0)
            {
                break;
            }

            foreach (var entry in batch)
            {
                if (!string.Equals(entry.PreviousHash, expectedPrevious, StringComparison.Ordinal))
                {
                    return Broken(entry.Id, checkedEntries, "An entry is missing or was changed before this one.");
                }

                if (!string.Equals(entry.EntryHash, Compute(entry), StringComparison.Ordinal))
                {
                    return Broken(entry.Id, checkedEntries, "This entry no longer matches its stored hash.");
                }

                expectedPrevious = entry.EntryHash!;
                afterId = entry.Id;
                checkedEntries++;
            }
        }

        return new ChainIntegrityDto
        {
            IsIntact = true,
            CheckedEntries = checkedEntries,
            Message = checkedEntries == 0
                ? "No entries yet."
                : $"Hash chain intact. {checkedEntries} entries checked."
        };
    }

    private static ChainIntegrityDto Broken(int entryId, int checkedEntries, string reason) => new()
    {
        IsIntact = false,
        CheckedEntries = checkedEntries,
        FirstBrokenEntryId = entryId,
        Message = $"Hash chain broken at entry {entryId}. {reason}"
    };
}
