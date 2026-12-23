using System;
using EvenBetterHandbook.Core;
using EvenBetterHandbook.Runtime;
using Vintagestory.API.Client;
using Vintagestory.API.Common;

namespace EvenBetterHandbook.PageIndex;

/// <summary>
/// The diagnostics command <c>.ebh debug comparepages run|quick|page|cancel</c> (config <c>RegisterDebugCommands</c>). Owns the running
/// <see cref="PageCompareRun"/> and stops it when the world is left. Created with the runtime, disposed with it. Main thread.
/// </summary>
internal sealed class PageCompareCommand : IDisposable
{
    private const int DefaultSpread = 200;
    private const int MaxSpread = 100000;
    private const string TaskName = "evenbetterhandbook-command-comparepages";

    private readonly HandbookRuntime runtime;
    private readonly ICoreClientAPI capi;
    private PageCompareRun? run;
    private bool registered;

    /// <summary>A start that waits for its main thread task; leaving the world or a cancel drops it.</summary>
    private object? pending;

    public PageCompareCommand(HandbookRuntime runtime)
    {
        this.runtime = runtime;
        capi = runtime.Api;
        // The language files are loaded by then (the descriptions are translated).
        capi.Event.LevelFinalize += Register;
        capi.Event.LeaveWorld += OnLeaveWorld;
    }

    /// <summary>
    /// The page build that is compared with the full list: the one the player sees. With <c>UsePageIndex</c> off it uses the full list too,
    /// and the comparison checks itself.
    /// </summary>
    private static IHandbookPageBuild CandidateBuild() => new IndexedPageBuild();

    private bool Running => pending is not null || run is { Finished: false };

    private void Register()
    {
        if (registered)
        {
            return;
        }
        registered = true;
        try
        {
            capi.ChatCommands.GetOrCreate("ebh")
                .WithDescription(HandbookText.L("command-ebh-desc"))
                .BeginSubCommand("debug")
                    .WithDescription(HandbookText.L("command-ebh-debug-desc"))
                    .BeginSubCommand("comparepages")
                        .WithDescription(HandbookText.L("command-ebh-comparepages-desc"))
                        .BeginSubCommand("run")
                            .WithDescription(HandbookText.L("command-ebh-comparepages-run-desc", DefaultSpread))
                            .WithExamples(".ebh debug comparepages run", ".ebh debug comparepages run 1000")
                            .WithArgs(capi.ChatCommands.Parsers.OptionalIntRange("count", 0, MaxSpread, DefaultSpread))
                            .HandleWith(args => Handle(() => Start(new PageCompareRequest((int)args[0], true, null))))
                        .EndSubCommand()
                        .BeginSubCommand("quick")
                            .WithDescription(HandbookText.L("command-ebh-comparepages-quick-desc", DefaultSpread))
                            .WithExamples(".ebh debug comparepages quick", ".ebh debug comparepages quick 50")
                            .WithArgs(capi.ChatCommands.Parsers.OptionalIntRange("count", 1, MaxSpread, DefaultSpread))
                            .HandleWith(args => Handle(() => Start(new PageCompareRequest((int)args[0], false, null))))
                        .EndSubCommand()
                        .BeginSubCommand("page")
                            .WithDescription(HandbookText.L("command-ebh-comparepages-page-desc"))
                            .WithExamples(".ebh debug comparepages page item-hammer-copper")
                            .WithArgs(capi.ChatCommands.Parsers.Word("code"))
                            .HandleWith(args => Handle(() => StartPage((string)args[0])))
                        .EndSubCommand()
                        .BeginSubCommand("cancel")
                            .WithDescription(HandbookText.L("command-ebh-comparepages-cancel-desc"))
                            .HandleWith(_ => Handle(Cancel))
                        .EndSubCommand()
                    .EndSubCommand()
                .EndSubCommand();
        }
        catch (Exception ex)
        {
            runtime.Logger.Error("Page comparison: Registering .ebh debug comparepages failed; the command is not available: {0}", ex);
        }
    }

    private TextCommandResult Handle(System.Func<TextCommandResult> action)
    {
        try
        {
            return action();
        }
        catch (Exception ex)
        {
            runtime.Logger.Error("Command .ebh debug comparepages failed: {0}", ex);
            return TextCommandResult.Error(HandbookText.L("command-ebh-comparepages-error"));
        }
    }

    private TextCommandResult StartPage(string code)
    {
        if (!IsReady(out HandbookSession? session))
        {
            return TextCommandResult.Error(HandbookText.L("command-ebh-comparepages-notready"));
        }
        // A page code, or the code of the item, block or cooking recipe (with "-pie" for its pie page).
        foreach (string known in new[] { code, "item-" + code, "block-" + code, "handbook-mealrecipe-" + code })
        {
            if (session!.Pages.Get(known) is { } page && (PageCompareRun.PageStack(page) is not null || PageCompareRun.MealCopy(capi, page) is not null))
            {
                return Start(new PageCompareRequest(0, false, known));
            }
        }
        return TextCommandResult.Error(HandbookText.L("command-ebh-comparepages-unknown", code.Replace("<", "&lt;", StringComparison.Ordinal)));
    }

    private TextCommandResult Start(PageCompareRequest request)
    {
        if (Running)
        {
            return TextCommandResult.Error(HandbookText.L("command-ebh-comparepages-busy"));
        }
        if (!IsReady(out _))
        {
            return TextCommandResult.Error(HandbookText.L("command-ebh-comparepages-notready"));
        }
        var token = new object();
        pending = token;
        capi.Event.EnqueueMainThreadTask(() => Begin(token, request), TaskName);
        return TextCommandResult.Success(HandbookText.L("command-ebh-comparepages-started"));
    }

    private void Begin(object token, PageCompareRequest request)
    {
        if (!ReferenceEquals(pending, token))
        {
            return;
        }
        pending = null;
        try
        {
            if (IsReady(out HandbookSession? session))
            {
                run = new PageCompareRun(runtime, session!, request, CandidateBuild());
            }
        }
        catch (Exception ex)
        {
            runtime.Logger.Error("Page comparison: Starting failed: {0}", ex);
            capi.ShowChatMessage(HandbookText.L("command-ebh-comparepages-error"));
        }
    }

    private bool IsReady(out HandbookSession? session)
    {
        session = runtime.Session;
        return session is not null && session.Builder.Plan.Stage == HandbookBuildStage.Done;
    }

    private TextCommandResult Cancel()
    {
        if (!Running)
        {
            return TextCommandResult.Error(HandbookText.L("command-ebh-comparepages-idle"));
        }
        pending = null;
        if (run is { } running)
        {
            // Not from inside the handler: ending disposes pages and Harmony patches.
            capi.Event.EnqueueMainThreadTask(() => Stop(running, "cancelled", true), TaskName + "-cancel");
        }
        return TextCommandResult.Success(HandbookText.L("command-ebh-comparepages-cancelling"));
    }

    private void OnLeaveWorld()
    {
        pending = null;
        if (run is { } running)
        {
            run = null;
            Stop(running, "world-left", false);
        }
    }

    private void Stop(PageCompareRun running, string status, bool tell)
    {
        try
        {
            running.Stop(status, tell);
        }
        catch (Exception ex)
        {
            runtime.Logger.Warning("Page comparison: Stopping failed: {0}", ex.Message);
        }
    }

    public void Dispose()
    {
        OnLeaveWorld();
        capi.Event.LevelFinalize -= Register;
        capi.Event.LeaveWorld -= OnLeaveWorld;
    }
}
