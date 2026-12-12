using SoulsFormats;
using StudioCore.Editors.MapEditor.ERWorldCreator;
using System.Buffers.Binary;
using Xunit;

namespace Smithbox.Tests.ERWorldCreator;

public class ERMilestone5TaeTests
{
    private static TAE.Template.BankTemplate ErLayout()
    {
        var file = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..",
            "Smithbox.Data", "Assets", "TAE", "ER", "Defs", "Character.xml"));
        Assert.True(File.Exists(file), $"Missing required ER TAE definition at {file}");
        // The full XML uses named enum defaults elsewhere (e.g. action 712).
        // Independently decode the actions used by these fixtures with their original definitions.
        var document = new System.Xml.XmlDocument();
        document.Load(file);
        foreach (System.Xml.XmlNode node in document.SelectNodes("//action[not(@id=1 or @id=2 or @id=96 or @id=112 or @id=128 or @id=129)]"))
            node.ParentNode.RemoveChild(node);
        return TAE.Template.ReadXMLDoc(document)[0];
    }

    private static TAE Source(TAE.TAEFormat format, params TAE.Event[] events)
    {
        var anim = new TAE.Animation(3001, new TAE.Animation.AnimMiniHeader.Standard { IsLoopByDefault = true }, "a000_003001.hkx")
        {
            Events = events.ToList(),
            EventGroups = events.Select(e => e.Group).Where(g => g != null).Distinct().ToList()
        };
        return new TAE
        {
            Format = format, ID = 123, EventBank = 19, Animations = [anim],
            Flags = [0, 0, 1, 0, 0, 0, 0, 0]
        };
    }

    [Fact]
    public void ErCharacterLayout_PreservesTimingAndSharedGroupsAndRewritesFallbacks()
    {
        var sounds = new TAE.EventGroup(128);
        var sound = new byte[32];
        BinaryPrimitives.WriteInt32LittleEndian(sound, 7);
        BinaryPrimitives.WriteInt32LittleEndian(sound.AsSpan(4), 765432);
        BinaryPrimitives.WriteInt32LittleEndian(sound.AsSpan(8), 901);
        BinaryPrimitives.WriteInt16LittleEndian(sound.AsSpan(16), -4);
        var fx = new byte[16];
        BinaryPrimitives.WriteInt32LittleEndian(fx, 12345);
        BinaryPrimitives.WriteInt16LittleEndian(fx.AsSpan(4), -1);
        var source = Source(TAE.TAEFormat.DS3,
            new TAE.Event(.1f, .25f, 129, 77, sound, false) { Group = sounds },
            new TAE.Event(.35f, .5f, 129, 0, sound, false) { Group = sounds },
            new TAE.Event(.6f, .7f, 96, 0, fx, false) { Group = new TAE.EventGroup(96) },
            new TAE.Event(.8f, .9f, 112, 0, fx, false) { Group = new TAE.EventGroup(112) },
            new TAE.Event(0, 1, 999, 0, new byte[16], false) { Group = new TAE.EventGroup(999) });
        var input = TAE.Read(source.Write(DCX.Type.None));
        var converted = ERCrossGameCharacterPortService.RemapTaeToEldenRing(input, "c8500",
            new ERTaeRemapOptions { FallbackFfxId = 202, FallbackSoundId = 999996016 }, out var stats);
        var raw = converted.Write(DCX.Type.None);
        // 64-bit SDT TAE, character bank observed in ER Golden Age c1350 and Convergence c2031.
        Assert.Equal(0x1000D, BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(8)));
        Assert.Equal(36L, BinaryPrimitives.ReadInt64LittleEndian(raw.AsSpan(0x30)));
        var reopened = TAE.Read(raw);
        Assert.Equal(36L, reopened.EventBank);
        Assert.Equal(208500, reopened.ID);
        var anim = Assert.Single(reopened.Animations, a => a.ID == 3001);
        Assert.True(Assert.IsType<TAE.Animation.AnimMiniHeader.Standard>(anim.MiniHeader).IsLoopByDefault);
        Assert.Equal("a000_003001.hkt", anim.AnimFileName);
        Assert.Equal(4, stats.KeptEventCount);
        Assert.Equal(1, stats.StrippedEventCount);
        Assert.Contains(999, stats.StrippedEventTypes);
        Assert.Equal(2, stats.RemappedVfxCount);
        Assert.Equal(2, stats.RemappedSoundCount);
        Assert.Equal(3, anim.EventGroups.Count);
        Assert.Same(anim.Events[0].Group, anim.Events[1].Group);
        Assert.Equal(128L, anim.Events[0].Group.GroupType);
        Assert.Equal(.1f, anim.Events[0].StartTime);
        Assert.Equal(.25f, anim.Events[0].EndTime);
        Assert.Equal(.35f, anim.Events[1].StartTime);
        Assert.Equal(77, anim.Events[0].Unk04);
        var layout = ErLayout();
        foreach (var ev in anim.Events)
            ev.ApplyTemplate(false, layout[ev.Type]);
        var p = anim.Events[0].Parameters;
        Assert.Equal(1, p["SoundType"]);
        Assert.Equal(999996016, p["SoundID"]);
        Assert.Equal(901, p["DummyPolyID"]);
        Assert.Equal((short)-4, p["StateInfo"]);
        Assert.Equal((sbyte)-1, p["SoundIDOffsetType"]);
        Assert.Equal(202, anim.Events[2].Parameters["FFXID"]);
        Assert.Equal(202, anim.Events[3].Parameters["FFXID"]);
        Assert.Equal(-1, anim.Events[3].Parameters["DummyPolyID"]);
        Assert.Equal(12345, BitConverter.ToInt32(input.Animations[0].Events[2].GetParameterBytes(false), 0));
    }

    [Fact]
    public void NightreignAttackAndBullet_UseErWidthsAndOffset()
    {
        var attack = new byte[32];
        BinaryPrimitives.WriteInt32LittleEndian(attack.AsSpan(8), 999);
        attack[13] = 2;
        attack[16] = 1;
        var bullet = new byte[24];
        BinaryPrimitives.WriteInt32LittleEndian(bullet, 410);
        BinaryPrimitives.WriteInt32LittleEndian(bullet.AsSpan(8), 21);
        bullet[17] = unchecked((byte)-7);
        bullet[19] = 1;
        var source = Source(TAE.TAEFormat.SDT,
            new TAE.Event(.3f, .6f, 1, 0, attack, false),
            new TAE.Event(.2f, .7f, 2, 0, bullet, false));
        var converted = ERCrossGameCharacterPortService.RemapTaeToEldenRing(source, "c8500",
            new ERTaeRemapOptions(), out var stats, ERPortSourceGame.Nightreign);
        var layout = ErLayout();
        var events = converted.Animations.Single(a => a.ID == 3001).Events;
        Assert.Equal(2, stats.KeptEventCount);
        Assert.Equal(16, layout[1].GetAllParametersByteCount());
        Assert.Equal(24, layout[2].GetAllParametersByteCount());
        Assert.Equal(16, events[0].GetParameterBytes(false).Length);
        Assert.Equal(24, events[1].GetParameterBytes(false).Length);
        var reopened = TAE.Read(converted.Write(DCX.Type.None)).Animations.Single(a => a.ID == 3001);
        var melee = reopened.Events[0];
        var shot = reopened.Events[1];
        melee.ApplyTemplate(false, layout[1]);
        shot.ApplyTemplate(false, layout[2]);
        Assert.Equal(999, melee.Parameters["BehaviorJudgeID"]);
        Assert.Equal((byte)2, melee.Parameters["Source"]);
        Assert.Equal(410, shot.Parameters["DummyPolyID"]);
        Assert.Equal(21, shot.Parameters["BehaviorJudgeID"]);
        Assert.Equal((sbyte)-7, shot.Parameters["Offset"]);
        Assert.Equal((byte)1, shot.Parameters["Source"]);
    }

    [Fact]
    public void Sekiro_DefaultEffectsAndLegacySound_AreExplicitAndReloadable()
    {
        var fx = new byte[32];
        BinaryPrimitives.WriteInt32LittleEndian(fx, 84001);
        BinaryPrimitives.WriteInt32LittleEndian(fx.AsSpan(4), 400);
        BinaryPrimitives.WriteInt16LittleEndian(fx.AsSpan(16), -7);
        var source = Source(TAE.TAEFormat.SDT,
            new TAE.Event(.2f, .3f, 96, 0, fx, false),
            new TAE.Event(.3f, .4f, 112, 0, fx[..16], false),
            new TAE.Event(.4f, .5f, 130, 0, new byte[24], false));
        var converted = ERCrossGameCharacterPortService.RemapTaeToEldenRing(source, "c8500",
            new ERTaeRemapOptions(), out var stats, ERPortSourceGame.Sekiro);
        Assert.Equal(2, stats.RemappedVfxCount);
        Assert.Equal(1, stats.RemappedSoundCount);
        Assert.Contains(stats.Warnings, text => text.Contains("type 130"));
        var events = TAE.Read(converted.Write(DCX.Type.None)).Animations.Single(a => a.ID == 3001).Events;
        Assert.Equal(new[] { 96, 112, 128 }, events.Select(ev => ev.Type));
        var layout = ErLayout();
        foreach (var ev in events)
            ev.ApplyTemplate(false, layout[ev.Type]);
        Assert.Equal(200001, events[0].Parameters["FFXID"]);
        Assert.Equal((short)-7, events[0].Parameters["StateInfo"]);
        Assert.Equal(0, events[1].Parameters["FFXID"]);
        Assert.Equal(400, events[1].Parameters["DummyPolyID"]);
        Assert.Equal(1, events[2].Parameters["SoundType"]);
        Assert.Equal(999996016, events[2].Parameters["SoundID"]);
        Assert.Equal(128L, events[2].Group.GroupType);
    }

    [Fact]
    public void InvalidEvents_AreReportedOrFailWhenStrippingIsDisabled()
    {
        var invalid = new byte[16];
        BinaryPrimitives.WriteInt32LittleEndian(invalid.AsSpan(8), 1000);
        var source = Source(TAE.TAEFormat.DS3,
            new TAE.Event(.3f, .6f, 1, 0, new byte[8], false),
            new TAE.Event(.4f, .6f, 1, 0, invalid, false),
            new TAE.Event(.4f, .6f, 308, 0, new byte[16], false),
            new TAE.Event(.4f, .6f, 96, 0, new byte[16], false));
        var converted = ERCrossGameCharacterPortService.RemapTaeToEldenRing(source, "c8500",
            new ERTaeRemapOptions { StripUnmappedVfx = true, FallbackFfxId = 0 }, out var stats);
        Assert.Empty(converted.Animations.Single(a => a.ID == 3001).Events);
        Assert.Equal(4, stats.StrippedEventCount);
        Assert.Equal(new[] { 1, 96, 308 }, stats.StrippedEventTypes.Order());
        var error = Assert.Throws<InvalidDataException>(() => ERCrossGameCharacterPortService.RemapTaeToEldenRing(
            source, "c8500", new ERTaeRemapOptions { StripIncompatibleEvents = false }, out _));
        Assert.Contains("3001", error.Message);
        Assert.Contains("8", error.Message);
    }
}
