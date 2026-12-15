
using CadToCode.Database;
using CadToCode.Database.Entities;
using CadToCode.Repositories.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace CadToCode.Repositories.Repository;

public sealed class UserRepository : IUserRepository
{
    private readonly ApplicationDbContext _db;

    public UserRepository(ApplicationDbContext db)
    {
        _db = db;
    }

    public Task<User?> GetByIdAsync(int id) =>
        _db.Users.FirstOrDefaultAsync(u => u.Id == id);

    public Task<User?> GetByEmailAsync(string email)
    {
        var normalizedEmail = email.Trim().ToLowerInvariant();

        return _db.Users.FirstOrDefaultAsync(
            u => u.Email.ToLower() == normalizedEmail);
    }

    public Task<bool> EmailExistsAsync(string email)
    {
        var normalizedEmail = email.Trim().ToLowerInvariant();

        return _db.Users.AnyAsync(
            u => u.Email.ToLower() == normalizedEmail);
    }

    public Task<bool> UserNameExistsAsync(string userName)
    {
        var normalizedName = userName.Trim().ToLowerInvariant();

        return _db.Users.AnyAsync(
            u => u.UserName.ToLower() == normalizedName);
    }

    public Task<bool> AnyUserExistsAsync() =>
        _db.Users.AnyAsync();

    public async Task<User> AddAsync(User user)
    {
        _db.Users.Add(user);
        await _db.SaveChangesAsync();
        return user;
    }
    public async Task UpdateAsync(User user)
    {
        _db.Users.Update(user);
        await _db.SaveChangesAsync();
    }
    public async Task UpdateLastLoginAsync(int id)
    {
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == id);

        if (user is null)
            return;

        user.LastLoginAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
    }
}
