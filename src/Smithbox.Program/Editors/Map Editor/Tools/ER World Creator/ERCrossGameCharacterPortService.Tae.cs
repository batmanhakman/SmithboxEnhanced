using SoulsFormats;
using StudioCore.Editors.ParamEditor;
using StudioCore.Editors.TimeActEditor;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace StudioCore.Editors.MapEditor.ERWorldCreator;

public static partial class ERCrossGameCharacterPortService
{
    // Checked against ER character TAEs at byte 0x30. This header field is independent
    // of the bankless Character.xml schema, which the Time Act Editor reads at index 0.
    private const long ErCharacterEventBank = 36;

    private static readonly Lazy<TAE.Template.BankTemplate> ErTaeLayout = new(() =>
        TAE.Template.ReadXMLFile(ERPortAssets.Find("TAE", "ER", "Defs", "Character.xml")
            ?? throw new FileNotFoundException("Missing Assets/TAE/ER/Defs/Character.xml."), ResolveTaeEnum)[0]);

    // Character.xml uses display names for some enum defaults. Resolve them as the Time Act Editor does.
    private static IEnumerable<KeyValuePair<string, string>> ResolveTaeEnum(string key)
    {
        var path = ERPortAssets.Find("TAE", "ER", "Enums", $"{key}.json")
            ?? throw new FileNotFoundException($"Missing Assets/TAE/ER/Enums/{key}.json.");
        var entry = JsonSerializer.Deserialize(File.ReadAllText(path), ParamEditorJsonSerializerContext.Default.ParamEnumEntry);
        return entry.Options.Select(o => KeyValuePair.Create(o.Names.FirstOrDefault(n => n.Language == "English")?.Text ?? o.Key, o.Key));
    }

    private static readonly Lazy<Dictionary<int, long>> ErTaeGroups = new(() =>
    {
        var file = ERPortAssets.Find("TAE", "ER", "Groups.json")
            ?? throw new FileNotFoundException("Missing Assets/TAE/ER/Groups.json.");
        var map = JsonSerializer.Deserialize(File.ReadAllText(file), TimeActEditorJsonSerializerContext.Default.TimeActGroupMap);
        return map.Groups.ToDictionary(entry => entry.EventType, entry => entry.GroupType);
    });

    private static readonly HashSet<int> ErCoreTaeEvents =
    [
        0, 1, 2, 5, 16, 24, 32, 64, 66, 67, 96, 112, 128, 129, 144, 193,
        224, 225, 226, 228, 232, 300, 301, 302, 304, 307, 320, 331, 500,
        600, 700, 703, 705, 712, 715, 760
    ];

    public static TAE RemapTaeToEldenRing(
        TAE sourceTae,
        string targetChrId,
        ERTaeRemapOptions options,
        out ERTaeRemapStats stats,
        ERPortSourceGame sourceGame = ERPortSourceGame.DS3)
    {
        ArgumentNullException.ThrowIfNull(sourceTae);
        options ??= new ERTaeRemapOptions();
        stats = new ERTaeRemapStats();

        var normChr = NormalizeChrId(targetChrId);
        if (normChr.Length != 5 || !int.TryParse(normChr.AsSpan(1), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out int chrNum))
            throw new InvalidDataException($"Invalid target TAE character '{targetChrId}'. Expected cNNNN.");
        var expected = sourceGame switch
        {
            ERPortSourceGame.DS3 => TAE.TAEFormat.DS3,
            ERPortSourceGame.Nightreign or ERPortSourceGame.Sekiro => TAE.TAEFormat.SDT,
            _ => throw new NotSupportedException($"Unsupported TAE source {sourceGame}.")
        };
        if (sourceTae.BigEndian || sourceTae.Format != expected)
            throw new InvalidDataException($"Expected little-endian {expected} TAE for {sourceGame}, got {sourceTae.Format} (big endian: {sourceTae.BigEndian}).");

        var erTae = new TAE
        {
            Format = TAE.TAEFormat.SDT,
            BigEndian = false,
            ID = 200000 + chrNum,
            Flags = [1, 0, 1, 2, 2, 1, 1, 1],
            SkeletonName = "skeleton.hkt",
            SibName = $"{normChr}.sib",
            EventBank = ErCharacterEventBank,
            Compression = DCX.Type.None,
            Animations = new List<TAE.Animation>()
        };

        foreach (var srcAnim in sourceTae.Animations)
        {
            stats.AnimationCount++;
            var animName = string.IsNullOrEmpty(srcAnim.AnimFileName)
                ? ""
                : Path.ChangeExtension(srcAnim.AnimFileName, ".hkt");
            var dstAnim = new TAE.Animation(
                srcAnim.ID,
                srcAnim.MiniHeader?.GetClone() ?? new TAE.Animation.AnimMiniHeader.Standard(),
                animName)
            {
                Events = new List<TAE.Event>(),
                EventGroups = new List<TAE.EventGroup>()
            };

            // Retain shared membership, split groups when their events use different ER group types.
            // Build groups only for retained events so stripping never leaves an empty track behind.
            var groups = new Dictionary<(TAE.EventGroup, long), TAE.EventGroup>();
            foreach (var srcEv in srcAnim.Events ?? [])
            {
                var dstEv = ConvertTaeEvent(srcAnim.ID, srcEv, sourceGame, options, stats);
                if (dstEv == null) continue;

                var type = ErTaeGroups.Value.GetValueOrDefault(dstEv.Type, (long)dstEv.Type);
                if (srcEv.Group == null || !groups.TryGetValue((srcEv.Group, type), out var group))
                {
                    group = new TAE.EventGroup(type);
                    dstAnim.EventGroups.Add(group);
                    if (srcEv.Group != null)
                        groups.Add((srcEv.Group, type), group);
                }
                dstEv.Group = group;
                dstAnim.Events.Add(dstEv);
                stats.KeptEventCount++;
            }

            erTae.Animations.Add(dstAnim);
        }

        // ER Havok behavior graphs start in default idle a000_000000 (TAE ID 0); synthesize if source chr omitted it
        if (erTae.Animations.Count > 0 && !erTae.Animations.Any(a => a.ID == 0))
        {
            var idle0 = new TAE.Animation(0, new TAE.Animation.AnimMiniHeader.Standard(), "a000_000000.hkt")
            {
                Events = new List<TAE.Event>(),
                EventGroups = new List<TAE.EventGroup>()
            };

            var idle20 = erTae.Animations.FirstOrDefault(a => a.ID == 20);
            if (idle20?.Events != null)
            {
                foreach (var srcEv in idle20.Events)
                {
                    if (srcEv.Type is not (16 or 224))
                        continue;
                    var rawBytes = srcEv.GetParameterBytes(false);
                    var grp = new TAE.EventGroup(srcEv.Type);
                    idle0.EventGroups.Add(grp);
                    idle0.Events.Add(new TAE.Event(srcEv.StartTime, srcEv.EndTime, srcEv.Type, srcEv.Unk04, (byte[])rawBytes.Clone(), false)
                    {
                        Group = grp
                    });
                }
            }

            erTae.Animations.Insert(0, idle0);
            stats.Warnings.Add("Added the missing ER idle timeline 0.");
        }

        return erTae;
    }

    private static TAE.Event ConvertTaeEvent(long animationId, TAE.Event src, ERPortSourceGame game,
        ERTaeRemapOptions options, ERTaeRemapStats stats)
    {
        TAE.Event Drop(string reason, bool explicitlyRequested = false)
        {
            if (!explicitlyRequested && !options.StripIncompatibleEvents)
                throw new InvalidDataException($"Animation {animationId}, event {src.Type}: {reason}. Enable stripping or correct the source TAE.");

            stats.StrippedEventCount++;
            stats.StrippedEventTypes.Add(src.Type);
            stats.Warnings.Add($"Dropped type {src.Type} ({reason}).");
            return null;
        }

        if (!float.IsFinite(src.StartTime) || !float.IsFinite(src.EndTime) || src.EndTime < src.StartTime)
            return Drop("invalid event interval");

        bool legacy = game is ERPortSourceGame.DS3 or ERPortSourceGame.Sekiro;
        int type = src.Type;
        if (type is 130 or 131 && legacy && options.RemapSoundsToFallback)
        {
            type = 128;
            stats.Warnings.Add($"Replaced legacy sound type {src.Type} with ER center-body sound (lost slot/voice data).");
        }
        if (!ErCoreTaeEvents.Contains(type) || !ErTaeLayout.Value.TryGetValue(type, out var layout))
            return Drop("no supported ER event layout");

        var raw = src.GetParameterBytes(false) ?? [];
        // SoulsFormats returns aligned bytes, including padding. Require the source fields
        // we actually consume, then emit the ER schema length without copying padding.
        int minimum = type switch
        {
            2 => legacy ? 18 : 20,
            96 => legacy ? 16 : 18,
            112 => 8,
            129 => legacy ? 18 : 29,
            193 => 8,
            700 => 40,
            _ => layout.GetAllParametersByteCount()
        };
        if (raw.Length < minimum)
            return Drop($"truncated payload, {raw.Length} bytes, need at least {minimum}");

        var dst = new TAE.Event(src.StartTime, src.EndTime, type, src.Unk04, (byte[])raw.Clone(), false);
        // Template serialization also resets ER's asserted/reserved bytes to their expected values.
        dst.ApplyTemplate(false, layout, lenientOnAssert: true);
        var fields = dst.Parameters;
        switch (type)
        {
            case 1:
                if ((int)fields["BehaviorJudgeID"] is < 0 or >= 1000)
                    return Drop("BehaviorJudgeID outside the 0–999 NPC variation");
                if (game == ERPortSourceGame.DS3)
                    fields["Source"] = (byte)0; // DS3 byte 13 is unnamed.
                if (!legacy && raw.Length > 16 && raw[16] != 0)
                    stats.Warnings.Add("Omitted the Nightreign-only AttackBehavior flag at byte 16.");
                break;
            case 2:
                int offset = legacy ? BinaryPrimitives.ReadInt16LittleEndian(raw.AsSpan(16)) : (sbyte)raw[17];
                if (offset is < sbyte.MinValue or > sbyte.MaxValue)
                    return Drop("BulletBehavior offset exceeds signed ER byte");
                fields["Offset"] = (sbyte)offset;
                fields["Unused11"] = (byte)0;
                if (legacy)
                {
                    fields["AttackIndex"] = 0;
                    fields["Unk12"] = (byte)0;
                    fields["Source"] = (byte)0;
                }
                stats.Warnings.Add("Bullet events retained. Check their BehaviorParam and Bullet references separately.");
                break;
            case 96:
            case 112:
                if (options.StripUnmappedVfx && options.FallbackFfxId <= 0)
                    return Drop("no FFX fallback requested", explicitlyRequested: true);
                if (type == 112 && game == ERPortSourceGame.DS3)
                    fields["DummyPolyID"] = (int)BinaryPrimitives.ReadInt16LittleEndian(raw.AsSpan(4));
                // ER references use 0 for floor-determined effects and 200001 for one-shot effects.
                int fallback = options.FallbackFfxId > 0 ? options.FallbackFfxId : type == 112 ? 0 : 200001;
                if ((int)fields["FFXID"] != fallback)
                {
                    fields["FFXID"] = fallback;
                    stats.RemappedVfxCount++;
                    stats.Warnings.Add($"Replaced type {type} effects with ER FFX {fallback}.");
                }
                break;
            case 128:
            case 129:
                if (type == 129 && (legacy || options.RemapSoundsToFallback))
                {
                    fields["UseChrSoundEmitter"] = true;
                    fields["OverrideSoundType"] = 1;
                    fields["OverrideSoundID"] = 0;
                    fields["SoundIDOffsetType"] = (sbyte)-1;
                    if (legacy) fields["PlaybackBehaviorType"] = (byte)0;
                }
                if (options.RemapSoundsToFallback)
                {
                    if (options.FallbackSoundId <= 0) return Drop("non-positive sound fallback");
                    if ((int)fields["SoundType"] != 1 || (int)fields["SoundID"] != options.FallbackSoundId || src.Type != type)
                        stats.RemappedSoundCount++;
                    fields["SoundType"] = 1;
                    fields["SoundID"] = options.FallbackSoundId;
                    stats.Warnings.Add($"Using ER character sound {options.FallbackSoundId} instead of source cues.");
                }
                else stats.Warnings.Add("Original sound IDs retained. Verify them in the ER sound banks.");
                break;
        }

        return dst;
    }

    private static BinderFile PortTaeEntry(BinderFile input, string srcChr, string dstChr, bool split,
        ERCharacterPortRequest request, ERCharacterPortResult result, HashSet<string> usedLeaves,
        HashSet<(int Animation, int Clip)> attacks, HashSet<int> judges)
    {
        var name = Path.GetFileName(input.Name.Replace('\\', '/'));
        try
        {
            var source = TAE.Read(input.Bytes.ToArray());
            var converted = RemapTaeToEldenRing(source, dstChr, request.TaeOptions, out var stats, request.SourceGame);
            // A split set (a00.tae, a02.tae, ...) carries distinct file and timeline IDs.
            // Assigning by enumeration order changes slots and collides with sparse IDs.
            if (split)
                converted.ID = source.ID;
            int id = !split && input.ID == 5000000 ? 3000000 : input.ID;
            var leaf = MapLeafNameForTarget(input.Name, srcChr, dstChr, $"{dstChr}_{id}.tae", usedLeaves);
            var bytes = converted.Write(DCX.Type.None);
            var check = TAE.Read(bytes);
            if (check.Format != TAE.TAEFormat.SDT || check.EventBank != ErCharacterEventBank
                || check.Animations.Count != converted.Animations.Count || check.ID != converted.ID)
                throw new InvalidDataException("ER TAE header or animation count changed during serialization.");

            foreach (var animation in check.Animations)
            {
                foreach (var ev in animation.Events)
                {
                    if (ev.Group == null)
                        throw new InvalidDataException($"Animation {animation.ID}, event {ev.Type} lost its group.");
                    ev.ApplyTemplate(false, ErTaeLayout.Value[ev.Type]);
                    if (ev.Type != 1) continue;
                    judges.Add((int)ev.Parameters["BehaviorJudgeID"]);
                    if (animation.ID is >= 3000 and <= 3030)
                    {
                        var clip = animation.MiniHeader is TAE.Animation.AnimMiniHeader.Standard { ImportsHKX: true } standard
                            ? standard.ImportHKXSourceAnimID : (int)animation.ID;
                        attacks.Add(((int)animation.ID, clip));
                    }
                }
            }

            AccumulateTaeStats(result.TaeStats, stats);
            if (stats.Warnings.Count > 0)
                result.Warnings.Add($"{name}: {stats.StrippedEventCount} stripped, {stats.RemappedSoundCount} sounds and {stats.RemappedVfxCount} effects remapped. {string.Join(" ", stats.Warnings)}");
            return new BinderFile(Binder.FileFlags.Flag1, id,
                $@"N:\GR\data\INTERROOT_win64\chr\{dstChr}\tae\{leaf}", bytes) { CompressionType = DCX.Type.None };
        }
        catch (Exception ex)
        {
            throw new InvalidDataException($"Cannot convert TAE '{name}': {ex.Message}", ex);
        }
    }
}
