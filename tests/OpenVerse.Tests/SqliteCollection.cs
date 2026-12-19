namespace OpenVerse.Tests;

// SqliteConnection.ClearAllPools() in their Dispose is process-wide, so these tests cannot run in parallel
[CollectionDefinition("Sqlite", DisableParallelization = true)]
public class SqliteCollection { }
