extern alias mod;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Xunit;
using Game = mod::EvenBetterHandbook.PageIndex;
using ModCore = mod::EvenBetterHandbook.Core;
using ModRuntime = mod::EvenBetterHandbook.Runtime;

namespace EvenBetterHandbook.Tests.PageIndex;

/// <summary>
/// A mod that ships as source gets a new assembly, with a new name, at every start of the game. Nothing saved may depend on that: with nothing
/// changed nothing is made again, neither by the page index nor by the handbook cache.
/// </summary>
[Collection(HarmonyPatchCollection.Name)]
public sealed class SourceModTests : HandbookTestWorld
{
    private const string FishType = "SourceMod.Fish";
    private readonly List<Mod> mods = new();
    private readonly string source;

    public SourceModTests()
    {
        IModLoader loader = GameStub.Make<IModLoader>(("get_Mods", _ => mods), ("GetModSystem", _ => registry));
        ((GameStub)(object)capi).Answers["get_ModLoader"] = _ => loader;
        source = Path.Combine(root, "sourcemod");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "Fish.cs"), "class Fish {}");
    }

    private ModRuntime.HandbookCodeIdentity Identity() => ModRuntime.HandbookCodeIdentity.Capture(capi);

    /// <summary>The identity of the source mod's assembly after a new start.</summary>
    private string IdentityAfterStart(string id = "sourcemod", bool withSystem = false)
    {
        Type type = TestMods.CompileSource(withSystem ? "SourceMod.System" : FishType, withSystem ? typeof(ModSystem) : typeof(Item));
        mods.Clear();
        mods.Add(TestMods.Loaded(id, source, type.Assembly, withSystem ? (ModSystem)Activator.CreateInstance(type)! : null));
        string identity = Identity().Of(type.Assembly);
        Assert.DoesNotContain(type.Assembly.GetName().Name!, identity);
        return identity;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheIdentityFollowsTheSourceAndNotTheAssembly(bool withSystem)
    {
        string first = IdentityAfterStart(withSystem: withSystem);
        Assert.Equal(first, IdentityAfterStart(withSystem: withSystem));
        // Another mod with the very same source.
        Assert.NotEqual(first, IdentityAfterStart("othermod", withSystem));
        File.WriteAllText(Path.Combine(source, "Fish.cs"), "class Fish { int legs; }");
        Assert.NotEqual(first, IdentityAfterStart(withSystem: withSystem));
    }

    [Fact]
    public void AModsDllIsStillNamedByItsBuild()
    {
        Type one = TestMods.Compile("dllmod", FishType, typeof(Item)), two = TestMods.Compile("dllmod", FishType, typeof(Item));
        ModRuntime.HandbookCodeIdentity codes = Identity();
        Assert.StartsWith("dllmod:", codes.Of(one.Assembly));
        Assert.NotEqual(codes.Of(one.Assembly), codes.Of(two.Assembly));
    }

    [Fact]
    public void AGenericTypeIsNamedWithoutTheAssemblysName()
    {
        string Name(out string full)
        {
            Type type = TestMods.CompileSource(FishType, typeof(Item));
            mods.Clear();
            mods.Add(TestMods.Loaded("sourcemod", source, type.Assembly));
            Type list = typeof(List<>).MakeGenericType(type);
            full = list.FullName!;
            return Identity().NameOf(list);
        }

        string first = Name(out string full), second = Name(out string otherFull);
        // What the game's runtime says differs at every start.
        Assert.NotEqual(full, otherFull);
        Assert.Equal(first, second);
        Assert.Contains(FishType, first);
        Assert.Equal("Vintagestory.API.Common.Item", Identity().NameOf(typeof(Item)));
    }

    /// <summary>The world after a new start: the mod's items are of its newly compiled class.</summary>
    private ItemStack[] Start()
    {
        Type fish = TestMods.CompileSource(FishType, typeof(Item));
        mods.Clear();
        mods.Add(TestMods.Loaded("sourcemod", source, fish.Assembly));
        collectibles.Clear();
        stacks.Clear();
        Add("game:stick", new Item());
        Add("game:fishraw", (Item)Activator.CreateInstance(fish)!);
        return stacks.ToArray();
    }

    private (int Restored, int Recomputed) LoadIndex()
    {
        using Game.PageIndexService service = Load(Start());
        return (service.Counts!.Restored, service.Counts.Recomputed);
    }

    [Fact]
    public void ThePageIndexAsksNothingAgainAtTheNextStart()
    {
        Assert.Equal((0, 2), LoadIndex());
        Assert.Equal((2, 0), LoadIndex());
        File.WriteAllText(Path.Combine(source, "Fish.cs"), "class Fish { int legs; }");
        Assert.Equal((1, 1), LoadIndex());
    }

    [Fact]
    public void TheHandbookCacheKeepsTheItemsPagesAtTheNextStart()
    {
        ulong Fingerprint()
        {
            Start();
            CollectibleObject fish = collectibles.Single(c => c.Code.Path == "fishraw");
            ulong? print = ModRuntime.HandbookFingerprinter.Capture(capi, logger, new ModCore.HandbookOnceLog()).CollectibleFingerprint(fish);
            Assert.Empty(log);
            return Assert.NotNull(print);
        }

        Assert.NotNull(Lang.CurrentLocale);
        ulong first = Fingerprint();
        Assert.Equal(first, Fingerprint());
        File.WriteAllText(Path.Combine(source, "Fish.cs"), "class Fish { int legs; }");
        Assert.NotEqual(first, Fingerprint());
    }
}
