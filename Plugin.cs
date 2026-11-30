using System;
using System.Globalization;
using System.Threading;
using Dalamud.Game.Command;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace PlapsSyncer;

public sealed class Plugin : IDalamudPlugin {
    private const string Command = "/plapsync";
    private const string Tag = "Plaps Syncer";
    private const string Usage = "/plapsync [full] [delay <seconds>] · /plapsync debug · /plapsync quiet";

    private readonly IDalamudPluginInterface pluginInterface;
    private readonly ICommandManager commands;
    private readonly IFramework framework;
    private readonly IChatGui chat;
    private readonly IPluginLog log;
    private readonly Configuration config;
    private readonly Syncer syncer;
    private readonly CancellationTokenSource cts = new();

    public Plugin(IDalamudPluginInterface pluginInterface, ICommandManager commands, IFramework framework,
                  IObjectTable objects, IChatGui chat, IPluginLog log, IDataManager data) {
        this.pluginInterface = pluginInterface;
        this.commands = commands;
        this.framework = framework;
        this.chat = chat;
        this.log = log;
        config = pluginInterface.GetPluginConfig() as Configuration ?? new Configuration();

        syncer = new Syncer(framework, objects, data, log,
            notify: msg => { if (!config.Quiet) chat.Print(msg, Tag); },
            warn: msg => chat.PrintError(msg, Tag),
            token: cts.Token);

        commands.AddHandler(Command, new CommandInfo(OnCommand) {
            HelpMessage = "Sync everyone's emote animation and its sounds. Args: full, delay <seconds>, debug, quiet.",
        });
    }

    private void OnCommand(string command, string args) {
        var parts = args.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var full = false;
        var delay = 0f;

        for (var i = 0; i < parts.Length; i++) {
            switch (parts[i].ToLowerInvariant()) {
                case "full":
                    full = true;
                    break;
                case "delay":
                    if (i + 1 >= parts.Length || !float.TryParse(parts[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out delay) || delay < 0) {
                        chat.PrintError("Usage: /plapsync delay <seconds>", Tag);
                        return;
                    }
                    i++;
                    break;
                case "debug": {
                    var dump = syncer.Dump();
                    log.Information($"[debug]\n{dump}");
                    foreach (var line in dump.Split('\n')) chat.Print(line, Tag);
                    return;
                }
                case "quiet":
                    config.Quiet = !config.Quiet;
                    pluginInterface.SavePluginConfig(config);
                    chat.Print(config.Quiet ? "Quiet: successful syncs won't print." : "Quiet off: syncs print a confirmation.", Tag);
                    return;
                case "help":
                    chat.Print(Usage, Tag);
                    return;
                default:
                    chat.PrintError($"Unknown argument '{parts[i]}'. {Usage}", Tag);
                    return;
            }
        }

        if (delay > 0)
            framework.RunOnTick(() => syncer.Sync(full), TimeSpan.FromSeconds(delay), cancellationToken: cts.Token);
        else
            framework.RunOnFrameworkThread(() => syncer.Sync(full));
    }

    public void Dispose() {
        commands.RemoveHandler(Command);
        cts.Cancel();
        cts.Dispose();
    }
}
