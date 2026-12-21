namespace Dalamud.Configuration;

/// <summary>Stands in for Dalamud's own interface, so the tests don't need Dalamud.</summary>
public interface IPluginConfiguration
{
    int Version { get; set; }
}
