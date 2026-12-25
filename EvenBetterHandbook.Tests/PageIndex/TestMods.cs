using System;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.Common;

namespace EvenBetterHandbook.Tests.PageIndex;

/// <summary>Mods as the game loads them: assemblies from memory, and the game's own record of a mod.</summary>
internal static class TestMods
{
    /// <summary>
    /// An assembly in memory with one class. Every call gives another module version id, as every compile does. The game names what it compiles
    /// from source after the mod's file and a new guid.
    /// </summary>
    public static Type Compile(string assembly, string type, Type? parent = null, string? staticMethod = null)
    {
        var builder = new PersistedAssemblyBuilder(new AssemblyName(assembly), typeof(object).Assembly);
        TypeBuilder made = builder.DefineDynamicModule(assembly).DefineType(type, TypeAttributes.Public | TypeAttributes.Class, parent ?? typeof(object));
        made.DefineDefaultConstructor(MethodAttributes.Public);
        if (staticMethod is not null)
        {
            made.DefineMethod(staticMethod, MethodAttributes.Public | MethodAttributes.Static, typeof(void), Type.EmptyTypes).GetILGenerator().Emit(OpCodes.Ret);
        }
        made.CreateType();
        using var file = new MemoryStream();
        builder.Save(file);
        Type loaded = Assembly.Load(file.ToArray()).GetType(type, throwOnError: true)!;
        Xunit.Assert.Equal("", loaded.Assembly.Location);
        return loaded;
    }

    /// <summary>A class of a mod that ships as source, as the game compiles it at one start.</summary>
    public static Type CompileSource(string type, Type parent) => Compile("sourcemod.zip" + Guid.NewGuid(), type, parent);

    /// <summary>The game's record of a loaded mod. <paramref name="system"/>: a mod system of it on this side; without one, the game only keeps
    /// the assembly.</summary>
    public static Mod Loaded(string id, string path, Assembly assembly, ModSystem? system = null)
    {
        Mod mod = (Mod)RuntimeHelpers.GetUninitializedObject(typeof(ModContainer));
        void Set(string property, object value) => AccessTools.Property(typeof(ModContainer), property).GetSetMethod(nonPublic: true)!.Invoke(mod, [value]);
        Set("Info", new ModInfo { ModID = id, Name = id });
        Set("SourcePath", path);
        Set("Systems", system is null ? Array.Empty<ModSystem>() : new[] { system });
        if (system is null)
        {
            AccessTools.PropertySetter(typeof(ModContainer), "Assembly").Invoke(mod, [assembly]);
        }
        return mod;
    }
}
