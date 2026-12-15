using CadToCode.Database;
using CadToCode.Database.Entities;
using CadToCode.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace CadToCode.Repositories.Repository;

public class FileRecordRepository : IFileRecordRepository
{
    private readonly ApplicationDbContext _context;

    public FileRecordRepository(ApplicationDbContext context)
    {
        _context = context;
    }

    public Task<FileRecord?> GetByIdAsync(int id, int userId, CancellationToken cancellationToken = default)
    {
        return _context.FileRecords
            .FirstOrDefaultAsync(f => f.Id == id && f.UploadedByUserId == userId, cancellationToken);
    }

    public async Task<IReadOnlyList<FileRecord>> GetRecentAsync(int userId, int take = 20, CancellationToken cancellationToken = default)
    {
        return await _context.FileRecords
            .AsNoTracking()
            .Where(f => f.UploadedByUserId == userId)
            .OrderByDescending(f => f.UploadedAt)
            .Take(Math.Clamp(take, 1, 100))
            .ToListAsync(cancellationToken);
    }

    public async Task AddAsync(FileRecord record, CancellationToken cancellationToken = default)
    {
        await _context.FileRecords.AddAsync(record, cancellationToken);
    }

    public void Update(FileRecord record)
    {
        _context.FileRecords.Update(record);
    }

    public void Remove(FileRecord record)
    {
        _context.FileRecords.Remove(record);
    }
}
