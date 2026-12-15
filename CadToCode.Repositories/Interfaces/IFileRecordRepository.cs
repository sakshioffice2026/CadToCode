using CadToCode.Database.Entities;

namespace CadToCode.Repositories.Interfaces;

public interface IFileRecordRepository
{
    Task<FileRecord?> GetByIdAsync(int id, int userId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<FileRecord>> GetRecentAsync(int userId, int take = 20, CancellationToken cancellationToken = default);

    Task AddAsync(FileRecord record, CancellationToken cancellationToken = default);

    void Update(FileRecord record);

    void Remove(FileRecord record);
}
