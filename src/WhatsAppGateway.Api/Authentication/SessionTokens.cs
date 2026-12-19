using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.IdentityModel.Tokens;
using WhatsAppGateway.Application.Configuration;
using WhatsAppGateway.Application.DTOs;
using WhatsAppGateway.Application.Interfaces;
using WhatsAppGateway.Domain.Entities;

namespace WhatsAppGateway.Api.Authentication;

public class SessionTokens(SymmetricSecurityKey key, AuthOptions options) : IAuthTokenService
{
    public const string Issuer = "WhatsAppGateway";
    public AccessTokenResult CreateAccessToken(User user)
    {
        var expires = DateTime.UtcNow.AddMinutes(options.AccessTokenMinutes);
        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new Claim("role", user.IsAdmin ? "Admin" : "Developer")
        };
        var token = new JwtSecurityToken(Issuer, Issuer, claims, expires: expires,
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256));
        return new AccessTokenResult(new JwtSecurityTokenHandler().WriteToken(token), expires);
    }
}
