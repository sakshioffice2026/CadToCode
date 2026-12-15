using CadToCode.Database.Entities;

namespace CadToCode.Repositories.Interfaces;

public interface IOperationRunRepository
{
    /// <summary>Gets a run, but only if it belongs to the given user.</summary>
    Task<OperationRun?> GetByIdAsync(int id, int userId, CancellationToken cancellationToken = default);

    /// <summary>Gets a run with its file, without a user check. For the background job runner only.</summary>
    Task<OperationRun?> GetForRunnerAsync(int id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<OperationRun>> GetRecentAsync(int userId, int take = 20, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<OperationRun>> GetByFileAsync(int fileRecordId, int userId, CancellationToken cancellationToken = default);

    /// <summary>Gets the newest sealed entry in the whole chain, or null when the chain is empty.</summary>
    Task<OperationRun?> GetLastSealedAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets sealed entries in chain order, starting after the given id (use 0 for the start).
    /// Used to verify the hash chain in batches.
    /// </summary>
    Task<IReadOnlyList<OperationRun>> GetSealedChainAsync(int afterId, int take, CancellationToken cancellationToken = default);

    Task AddAsync(OperationRun run, CancellationToken cancellationToken = default);

    void Update(OperationRun run);
}
