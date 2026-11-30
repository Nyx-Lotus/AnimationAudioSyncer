using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using EmoteMode = Lumina.Excel.Sheets.EmoteMode;
using ObjectType = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.ObjectType;

namespace PlapsSyncer;

/// <summary>
/// Why this exists: /heels emotesync only rewinds the Havok skeleton (hkaAnimationControl.LocalTime = 0).
/// Sounds and VFX are keys on the emote's scheduler timeline, which keeps its own clock, so after a
/// skeleton-only rewind every sound fires at the old loop boundary. Here we restart the emote's timeline
/// itself, on the same frame for everyone, so the skeleton, sounds and VFX all start from frame 0 together.
/// </summary>
internal sealed unsafe class Syncer {
    // ActionTimeline row the game (and Brio) uses to blend back to the base idle. Only used by the fallback.
    private const ushort IdleTimeline = 3;

    private readonly IFramework framework;
    private readonly IObjectTable objects;
    private readonly IDataManager data;
    private readonly IPluginLog log;
    private readonly Action<string> notify;
    private readonly Action<string> warn;
    private readonly CancellationToken token;

    // Bumped on every sync so a late verification from an older sync never acts on a newer one.
    private int generation;

    public Syncer(IFramework framework, IObjectTable objects, IDataManager data, IPluginLog log,
                  Action<string> notify, Action<string> warn, CancellationToken token) {
        this.framework = framework;
        this.objects = objects;
        this.data = data;
        this.log = log;
        this.notify = notify;
        this.warn = warn;
        this.token = token;
    }

    private sealed class Target {
        public required ushort ObjectIndex;
        public required uint EntityId;
        public required string Name;
        public required ushort LoopId;
        public required ushort IntroId;
        public required nint SchedulerBefore;
        public required float TimestampBefore;
    }

    // ---------------------------------------------------------------- sync

    public void Sync(bool full) {
        var gen = ++generation;
        var targets = CollectTargets();
        if (targets.Count == 0) {
            warn("Nobody nearby is in a looping emote.");
            return;
        }

        foreach (var t in targets) Restart(t, full);
        log.Information($"[sync #{gen}] restarted {targets.Count} ({(full ? "full" : "loop")}): " +
                        string.Join(", ", targets.Select(t => $"{t.Name} tl={t.LoopId}" + (full ? $"/intro={t.IntroId}" : ""))));

        After(1, () => Verify(gen, targets, full, attempt: 1));
    }

    private List<Target> CollectTargets() {
        var list = new List<Target>();
        foreach (var pc in objects.OfType<IPlayerCharacter>()) {
            var c = (Character*)pc.Address;
            if (c == null || c->DrawObject == null) continue;
            if (c->Mode is not (CharacterModes.EmoteLoop or CharacterModes.InPositionLoop)) continue;

            var seq = &c->Timeline.TimelineSequencer;
            var loopId = seq->TimelineIds[0];
            if (loopId == 0) continue;

            var sched = seq->GetSchedulerTimeline(0);
            list.Add(new Target {
                ObjectIndex = c->GameObject.ObjectIndex,
                EntityId = c->GameObject.EntityId,
                Name = pc.Name.TextValue,
                LoopId = loopId,
                IntroId = IntroFor(c->ModeParam),
                SchedulerBefore = (nint)sched,
                TimestampBefore = sched == null ? float.NaN : sched->CurrentTimestamp,
            });
        }
        return list;
    }

    private ushort IntroFor(byte emoteModeId) {
        var mode = data.GetExcelSheet<EmoteMode>().GetRowOrDefault(emoteModeId);
        if (mode == null) return 0;
        var emote = mode.Value.StartEmote.ValueNullable;
        if (emote == null) return 0;
        // Emote.ActionTimeline: [0] loop, [1] intro, [2] ground, [3] chair, [4] upper body
        return (ushort)emote.Value.ActionTimeline[1].RowId;
    }

    private Character* Resolve(Target t) {
        var obj = objects[t.ObjectIndex];
        if (obj == null || obj.EntityId != t.EntityId) return null;
        return (Character*)obj.Address;
    }

    private void Restart(Target t, bool full) {
        var c = Resolve(t);
        if (c == null) return;
        if (full && t.IntroId != 0)
            c->Timeline.PlayActionTimeline(t.IntroId, t.LoopId);
        else
            c->Timeline.TimelineSequencer.PlayTimeline(t.LoopId);
    }

    private bool Restarted(Target t) {
        var c = Resolve(t);
        if (c == null) return true; // gone; nothing left to fix
        var sched = c->Timeline.TimelineSequencer.GetSchedulerTimeline(0);
        if (sched == null) return false;
        if ((nint)sched != t.SchedulerBefore) return true;          // a fresh timeline object was scheduled
        return sched->CurrentTimestamp < t.TimestampBefore;          // same object, clock rewound
    }

    private void Verify(int gen, List<Target> targets, bool full, int attempt) {
        if (gen != generation) return;
        var stuck = targets.Where(t => !Restarted(t)).ToList();

        if (stuck.Count == 0) {
            log.Information($"[sync #{gen}] confirmed on attempt {attempt}");
            notify(targets.Count == 1 ? $"Synced {targets[0].Name}." : $"Synced {targets.Count} players.");
            return;
        }

        log.Warning($"[sync #{gen}] attempt {attempt}: timeline didn't restart for {string.Join(", ", stuck.Select(s => s.Name))}");

        if (attempt >= 2) {
            warn($"Couldn't confirm a restart for {string.Join(", ", stuck.Select(s => s.Name))}. Run /plapsync debug and check the log.");
            return;
        }

        // Fallback: the game ignored replaying the timeline that's already in the slot. Bounce everyone
        // (not just the stuck ones, or they'd end up a tick apart) through idle, then replay the emote.
        foreach (var t in targets) {
            var c = Resolve(t);
            if (c != null) c->Timeline.TimelineSequencer.PlayTimeline(IdleTimeline);
        }
        After(1, () => {
            if (gen != generation) return;
            foreach (var t in targets) Restart(t, full);
            After(1, () => Verify(gen, targets, full, attempt: 2));
        });
    }

    private void After(int ticks, Action action) {
        framework.RunOnTick(() => {
            try { action(); }
            catch (Exception ex) { log.Error(ex, "Plaps Syncer tick action failed"); }
        }, delayTicks: ticks, cancellationToken: token);
    }

    // ---------------------------------------------------------------- debug

    public string Dump() {
        var sb = new StringBuilder();
        var count = 0;
        foreach (var pc in objects.OfType<IPlayerCharacter>()) {
            var c = (Character*)pc.Address;
            if (c == null) continue;
            var isLocal = c->GameObject.ObjectIndex == 0;
            if (!isLocal && c->Mode is not (CharacterModes.EmoteLoop or CharacterModes.InPositionLoop)) continue;
            count++;

            var seq = &c->Timeline.TimelineSequencer;
            sb.Append($"{pc.Name.TextValue}: mode={c->Mode}({c->ModeParam}) cpose={c->EmoteController.CPoseState} speed={c->Timeline.OverallSpeed:F2}\n");

            for (var slot = 0u; slot < 14; slot++) {
                var id = seq->TimelineIds[(int)slot];
                if (id == 0) continue; // don't chase scheduler pointers for idle slots
                var sched = seq->GetSchedulerTimeline(slot);
                var key = sched == null ? "-" : sched->ActionTimelineKey.ToString();
                var ts = sched == null ? "-" : sched->CurrentTimestamp.ToString("F3");
                sb.Append($"  slot{slot}: tl={id} key={key} sched=0x{(nint)sched:X} t={ts} slotSpeed={seq->TimelineSpeeds[(int)slot]:F2}\n");
            }

            if (TryGetHavok(c, out var local, out var duration, out var playback))
                sb.Append($"  havok: t={local:F3}/{duration:F3} playback={playback:F2}\n");
            else
                sb.Append("  havok: (no skeleton)\n");
        }
        return count == 0 ? "No emoting players found." : sb.ToString().TrimEnd();
    }

    private static bool TryGetHavok(Character* c, out float localTime, out float duration, out float playback) {
        localTime = duration = playback = 0;
        if (c->DrawObject == null || c->DrawObject->GetObjectType() != ObjectType.CharacterBase) return false;
        var skeleton = ((CharacterBase*)c->DrawObject)->Skeleton;
        if (skeleton == null || skeleton->PartialSkeletonCount < 1) return false;
        var animated = skeleton->PartialSkeletons[0].GetHavokAnimatedSkeleton(0);
        if (animated == null || animated->AnimationControls.Length < 1) return false;
        var control = animated->AnimationControls[0].Value;
        if (control == null) return false;

        localTime = control->hkaAnimationControl.LocalTime;
        playback = control->PlaybackSpeed;
        var binding = control->hkaAnimationControl.Binding.ptr;
        if (binding != null && binding->Animation.ptr != null) duration = binding->Animation.ptr->Duration;
        return true;
    }
}
