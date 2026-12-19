namespace OpenVerse.Tests;

// ShadowBridge keeps the pair, pool and solo mirror in statics, so tests that boot or drive an engine stomp each other
[CollectionDefinition("Engine", DisableParallelization = true)]
public class EngineCollection { }

static class LegacyEngine
{
    public static IDisposable Pin() => EnvPin.Set("OPENVERSE_ENGINE_TWIN", "0");
}

static class EnvPin
{
    public static IDisposable Set(string name, string? value)
    {
        var was = Environment.GetEnvironmentVariable(name);
        Environment.SetEnvironmentVariable(name, value);
        return new Restore(name, was);
    }

    sealed class Restore(string name, string? was) : IDisposable
    {
        public void Dispose() => Environment.SetEnvironmentVariable(name, was);
    }
}
