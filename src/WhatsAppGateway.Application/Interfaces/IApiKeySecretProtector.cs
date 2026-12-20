namespace WhatsAppGateway.Application.Interfaces;

public interface IApiKeySecretProtector
{
    string Protect(Guid id, string secret);
    string Unprotect(Guid id, string envelope, out bool needsRotation);
}
