using System;
using EvenBetterHandbook.Core;
using Vintagestory.API.Common;

namespace EvenBetterHandbook.Runtime;

/// <summary>
/// EvenBetterHandbook's one logger: wraps the game's raw client logger (<c>api.Logger</c>; never <c>Mod.Logger</c>, which adds its own
/// <c>[evenbetterhandbook] </c>) and prints every line with exactly one <c>[EvenBetterHandbook] </c> prefix
/// (<see cref="HandbookLogFormat"/>). An <see cref="ILogger"/>, so it is the logger the mod system hands to the runtime and everything
/// it creates. Write messages as constant format strings with <c>{n}</c> arguments and without the prefix (a hand-written prefix is kept,
/// not doubled). Null-safe (no raw logger: nothing is logged) and never throws.
/// </summary>
public sealed class HandbookLog : LoggerBase
{
    private readonly ILogger? raw;

    public HandbookLog(ILogger? raw)
    {
        this.raw = raw;
    }

    protected override void LogImpl(EnumLogType logType, string format, params object[] args)
    {
        if (raw is null)
        {
            return;
        }
        try
        {
            bool hasArgs = args is { Length: > 0 };
            raw.Log(logType, HandbookLogFormat.Line(format, hasArgs), hasArgs ? args : Array.Empty<object>());
        }
        catch
        {
            // Logging never takes the handbook down.
        }
    }
}
