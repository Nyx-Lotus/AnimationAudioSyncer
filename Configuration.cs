using Dalamud.Configuration;

namespace PlapsSyncer;

public sealed class Configuration : IPluginConfiguration {
    public int Version { get; set; } = 1;

    /// <summary>When true, a successful sync prints nothing to chat (problems still print).</summary>
    public bool Quiet { get; set; }
}
