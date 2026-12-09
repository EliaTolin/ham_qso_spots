namespace HamQso.Spots.Application.StationSources;

internal static class SourceError
{
    /// <summary>What station_source_runs keeps of an error: its type and message, nothing of the request.</summary>
    public static string Describe(Exception e) => $"{e.GetType().Name}: {e.Message}";
}
