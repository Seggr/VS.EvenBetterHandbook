using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using EvenBetterHandbook.Core;
using HarmonyLib;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace EvenBetterHandbook.Runtime;

/// <summary>
/// The pie recipes of the handbook, made once for all who need them: the recipe stage, which makes their pages, and an item page opened before
/// that stage, as the game's page goes through them without looking whether they are there. Making them takes a second or two in a large game,
/// so it starts with the build, before there is a page to open, on a thread of its own.
/// <para>
/// The main thread reads the names of the handbook's stacks then, which may write to a stack, so no other thread may go through them. This one
/// gets copies, made on the main thread: of the stacks that have <c>inPieProperties</c>, all the game's method looks at; of every stack when
/// another mod patches that method (A Culinary Artillery replaces it), as nobody knows what the patch looks at. The recipes are the same: the
/// game copies every stack into them anyway.
/// </para>
/// </summary>
internal sealed class HandbookPieRecipes
{
    private static readonly MethodInfo? Method = AccessTools.DeclaredMethod(typeof(BlockPie), nameof(BlockPie.GetHandbookRecipes),
        new[] { typeof(ICoreAPI), typeof(ItemStack[]) });

    private readonly Task<CookingRecipe[]> making;
    private long elapsedMs;

    private HandbookPieRecipes(CookingRecipe[] there) => making = Task.FromResult(there);

    private HandbookPieRecipes(ICoreClientAPI capi, ItemStack[] all)
    {
        All = all;
        ItemStack[] own = Copies(all);
        Copied = own.Length;
        making = Task.Factory.StartNew(() =>
        {
            var watch = Stopwatch.StartNew();
            try
            {
                return HandbookRecipeStage.MakePies(capi, own);
            }
            finally
            {
                Volatile.Write(ref elapsedMs, watch.ElapsedMilliseconds);
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    /// <summary>The recipes the ObjectCache has already.</summary>
    public static HandbookPieRecipes There(CookingRecipe[] recipes) => new(recipes);

    /// <summary>Starts to make the recipes over <paramref name="all"/>, the handbook's stacks. Main thread.</summary>
    public static HandbookPieRecipes Start(ICoreClientAPI capi, ItemStack[] all) => new(capi, all);

    /// <summary>The handbook's stacks they are made over; null: they were there.</summary>
    public ItemStack[]? All { get; }

    /// <summary>How many stacks were copied for it.</summary>
    public int Copied { get; }

    /// <summary>How long making them took (0: not done, or they were there).</summary>
    public long ElapsedMs => Volatile.Read(ref elapsedMs);

    /// <summary>Whether they are made, or could not be (<see cref="Error"/>).</summary>
    public bool IsDone => making.IsCompleted;

    public Exception? Error => making.Exception?.InnerException;

    /// <summary>The recipes; waits for them. Any thread. Throws what the game's method throws, or that <paramref name="cancel"/> was.</summary>
    public CookingRecipe[] Take(CancellationToken cancel) => making.WaitAsync(cancel).GetAwaiter().GetResult();

    /// <summary>The recipes; waits for them no longer than <paramref name="limit"/>. Throws what the game's method throws, or a
    /// <see cref="TimeoutException"/>.</summary>
    public CookingRecipe[] Take(TimeSpan limit) => making.WaitAsync(limit).GetAwaiter().GetResult();

    /// <summary>Copies of the stacks the pie recipes are made of, in their order. Main thread.</summary>
    internal static ItemStack[] Copies(ItemStack[] all)
    {
        bool every = Method is null || HandbookPatchOwners.Foreign(Harmony.GetPatchInfo(Method)?.Owners, EvenBetterHandbookModSystem.HarmonyId).Count > 0;
        var copies = new List<ItemStack>();
        foreach (ItemStack? stack in all)
        {
            if (stack?.Collectible is null || (!every && stack.ItemAttributes?["inPieProperties"]?.Exists != true))
            {
                continue;
            }
            try
            {
                copies.Add(stack.Clone());
            }
            catch (Exception)
            {
                // Another mod's attributes that cannot be copied: the game cannot make a recipe of the stack either.
            }
        }
        return copies.ToArray();
    }
}
