using Xunit;

namespace WhatsAppGateway.IntegrationTests;

[CollectionDefinition(nameof(ApiTestCollection))]
public class ApiTestCollection : ICollectionFixture<ApiTestFactory>
{
}
