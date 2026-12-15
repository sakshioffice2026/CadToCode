using CadToCode.Database;
using CadToCode.Database.Entities;
using CadToCode.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace CadToCode.Repositories.Repository;

public class OperationRunRepository : IOperationRunRepository
{
    private readonly ApplicationDbContext _context;

    public OperationRunRepository(ApplicationDbContext context)
    {
        _context = context;
    }

    public Task<OperationRun?> GetByIdAsync(int id, int userId, CancellationToken cancellationToken = default)
    {
        return _context.OperationRuns
            .Include(r => r.FileRecord)
            .FirstOrDefaultAsync(r => r.Id == id && r.RunByUserId == userId, cancellationToken);
    }

    public Task<OperationRun?> GetForRunnerAsync(int id, CancellationToken cancellationToken = default)
    {
        return _context.OperationRuns
            .Include(r => r.FileRecord)
            .FirstOrDefaultAsync(r => r.Id == id, cancellationToken);
    }

    public async Task<IReadOnlyList<OperationRun>> GetRecentAsync(int userId, int take = 20, CancellationToken cancellationToken = default)
    {
        return await _context.OperationRuns
            .AsNoTracking()
            .Include(r => r.FileRecord)
            .Where(r => r.RunByUserId == userId)
            .OrderByDescending(r => r.Id)
            .Take(Math.Clamp(take, 1, 200))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<OperationRun>> GetByFileAsync(int fileRecordId, int userId, CancellationToken cancellationToken = default)
    {
        return await _context.OperationRuns
            .AsNoTracking()
            .Where(r => r.FileRecordId == fileRecordId && r.RunByUserId == userId)
            .OrderByDescending(r => r.Id)
            .ToListAsync(cancellationToken);
    }

    public Task<OperationRun?> GetLastSealedAsync(CancellationToken cancellationToken = default)
    {
        return _context.OperationRuns
            .AsNoTracking()
            .Where(r => r.EntryHash != null)
            .OrderByDescending(r => r.Id)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<OperationRun>> GetSealedChainAsync(int afterId, int take, CancellationToken cancellationToken = default)
    {
        return await _context.OperationRuns
            .AsNoTracking()
            .Include(r => r.FileRecord)
            .Where(r => r.EntryHash != null && r.Id > afterId)
            .OrderBy(r => r.Id)
            .Take(Math.Clamp(take, 1, 1000))
            .ToListAsync(cancellationToken);
    }

    public async Task AddAsync(OperationRun run, CancellationToken cancellationToken = default)
    {
        await _context.OperationRuns.AddAsync(run, cancellationToken);
    }

    public void Update(OperationRun run)
    {
        _context.OperationRuns.Update(run);
    }
}
