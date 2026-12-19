using Microsoft.AspNetCore.Identity;
using WhatsAppGateway.Application.Interfaces;
using WhatsAppGateway.Domain.Entities;

namespace WhatsAppGateway.Infrastructure.Security;

public class AspNetIdentityPasswordHashingService : IPasswordHashingService
{
    private readonly PasswordHasher<User> _hasher = new();

    public string HashPassword(User user, string password) => _hasher.HashPassword(user, password);

    public bool VerifyPassword(User user, string password) =>
        _hasher.VerifyHashedPassword(user, user.PasswordHash, password) is
            PasswordVerificationResult.Success or PasswordVerificationResult.SuccessRehashNeeded;
}
