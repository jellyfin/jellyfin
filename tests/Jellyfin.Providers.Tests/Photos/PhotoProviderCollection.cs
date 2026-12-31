using Xunit;

namespace Jellyfin.Providers.Tests.Photos;

// The tests temporarily replace the shared BaseItem.FileSystem.
[CollectionDefinition(DisableParallelization = true)]
public class PhotoProviderCollection;
