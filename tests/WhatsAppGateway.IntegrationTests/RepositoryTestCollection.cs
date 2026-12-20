using Xunit;

namespace WhatsAppGateway.IntegrationTests;

[CollectionDefinition(nameof(RepositoryTestCollection))]
public class RepositoryTestCollection : ICollectionFixture<PostgresContainerFixture>
{
}
