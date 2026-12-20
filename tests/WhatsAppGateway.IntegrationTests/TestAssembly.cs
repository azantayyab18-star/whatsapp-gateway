using Xunit;

// WebApplicationFactory fixtures configure their Docker database through process-wide variables.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
