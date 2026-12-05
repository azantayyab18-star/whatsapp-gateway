using Xunit;

namespace WhatsAppGateway.IntegrationTests;

// Lets every *RepositoryTests class share a single PostgreSqlContainer
// instead of each spinning up its own — faster, still a real database.
// Separate from DatabaseIntegrationTests (Phase 2), which keeps its own
// dedicated container via IClassFixture<PostgresContainerFixture> directly.
[CollectionDefinition(nameof(RepositoryTestCollection))]
public class RepositoryTestCollection : ICollectionFixture<PostgresContainerFixture>
{
}
