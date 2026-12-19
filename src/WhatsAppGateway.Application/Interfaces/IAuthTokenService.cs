using WhatsAppGateway.Application.DTOs;
using WhatsAppGateway.Domain.Entities;

namespace WhatsAppGateway.Application.Interfaces;

public interface IAuthTokenService
{
    AccessTokenResult CreateAccessToken(User user);
}
