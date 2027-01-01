namespace SafuEd.Lambdas.Shared;

/// <summary>Reads settings that the SAM template passes in as environment variables.</summary>
public static class Settings
{
    public static string Get(string name) =>
        Environment.GetEnvironmentVariable(name)
        ?? throw new InvalidOperationException($"Environment variable {name} is not set");
}
