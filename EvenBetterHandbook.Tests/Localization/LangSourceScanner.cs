using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace EvenBetterHandbook.Tests.Localization;

/// <summary>
/// Reads the mod's C# source: which of its own lang keys it uses, and texts that reach the player without one. It sees a literal in the call
/// itself (also in <c>?:</c>, <c>??</c>, <c>+</c>, <c>switch</c> and <c>string.Format</c>), not one that comes from a variable or a method:
/// that part is for the review (framework lesson PRC-19).
/// </summary>
internal sealed class LangSourceScanner
{
    private const string Domain = "evenbetterhandbook:";

    /// <summary>Lang key starts that the source completes at run time (<c>HandbookSearchScopes.LangKey</c>, <c>HandbookTierCodes.LangKey</c>).</summary>
    internal static readonly string[] RunTimeKeyStarts = { "scope-", "group-" };

    /// <summary>Calls and types whose first argument is a text on the screen; their other arguments are often element keys.</summary>
    private static readonly HashSet<string> ScreenCalls = new(StringComparer.Ordinal)
    {
        "AddAutoSizeHoverText", "AddButton", "AddDialogTitleBar", "AddDialogTitleBarWithBg", "AddDynamicText", "AddHoverText", "AddRichtext",
        "AddSmallButton", "AddStaticText", "AddStaticTextAutoBoxSize", "AddStaticTextAutoFontSize", "AddToggleButton", "AddTranspHoverText",
        "GenTextTexture", "SetNewText", "SetNewTextAsync", "SetPlaceHolderText", "ShowChatMessage", "ShowChatNotification",
        "WithAdditionalInformation", "WithDesc", "WithDescription",
    };

    /// <summary>As <see cref="ScreenCalls"/>, but the text is not the first argument.</summary>
    private static readonly HashSet<string> ScreenCallsWithTheTextLater = new(StringComparer.Ordinal)
    {
        "AddDropDown", "AddMultiSelectDropDown", "AddTextToggleButtons", "GuiDialogConfirm", "GuiElementDynamicText", "GuiElementHoverText",
        "GuiElementListMenu", "GuiElementStaticText", "GuiElementTextButton", "GuiElementToggleButton", "LinkTextComponent", "RegisterHotKey",
        "RichTextComponent", "SetHotKey", "TriggerChatMessage", "TriggerIngameError",
    };

    /// <summary>Types whose <c>Name</c> is a text on the screen.</summary>
    private static readonly HashSet<string> NamedOnScreen = new(StringComparer.Ordinal) { "GuiTab", "VanillaTab" };

    private static readonly Regex Tag = new("<[^<>]*>", RegexOptions.CultureInvariant);
    private static readonly Regex Word = new(@"\p{L}{2}", RegexOptions.CultureInvariant);

    /// <summary>The keys (without the domain) the source asks for literally.</summary>
    internal HashSet<string> Keys { get; } = new(StringComparer.Ordinal);

    /// <summary><c>file:line: what is wrong</c>.</summary>
    internal List<string> Problems { get; } = new();

    /// <summary>The whole source of the mod.</summary>
    internal static LangSourceScanner OfTheMod()
    {
        var scanner = new LangSourceScanner();
        string root = LangFileChecker.RepoRoot();
        foreach (string project in new[] { "EvenBetterHandbook", "EvenBetterHandbook.Search" })
        {
            foreach (string file in Directory.GetFiles(Path.Combine(root, project), "*.cs", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (relative.Split('/')[1] is not ("bin" or "obj"))
                {
                    scanner.Add(relative, File.ReadAllText(file));
                }
            }
        }
        return scanner;
    }

    internal void Add(string file, string source)
    {
        SyntaxTree tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview));
        SyntaxNode root = tree.GetRoot();
        foreach (Diagnostic error in tree.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error))
        {
            Report(file, error.Location, "cannot be read: " + error.Id);
        }
        foreach (SyntaxNode node in root.DescendantNodes())
        {
            switch (node)
            {
                case InvocationExpressionSyntax call:
                    AddKeys(file, call);
                    FindScreenText(file, NameOf(call.Expression), call.Expression, call.ArgumentList);
                    break;
                case BaseObjectCreationExpressionSyntax creation:
                    FindScreenText(file, (creation as ObjectCreationExpressionSyntax)?.Type.ToString() ?? "", null, creation.ArgumentList);
                    FindTabNames(file, creation);
                    break;
                case LiteralExpressionSyntax literal when literal.Token.Value is string text && text.StartsWith(Domain, StringComparison.Ordinal):
                    AddFullKey(file, literal, text[Domain.Length..]);
                    break;
                case InterpolatedStringExpressionSyntax interpolated when Text(interpolated)!.StartsWith(Domain, StringComparison.Ordinal):
                    Report(file, node.GetLocation(), "a lang key must be a plain text to be found");
                    break;
            }
        }
    }

    private void AddFullKey(string file, SyntaxNode node, string key)
    {
        if (!key.EndsWith('-'))
        {
            Keys.Add(key);
        }
        else if (!RunTimeKeyStarts.Contains(key))
        {
            Report(file, node.GetLocation(), "\"" + key + "\" is completed at run time; add it to " + nameof(RunTimeKeyStarts) + " and its keys to the test");
        }
    }

    /// <summary>The key of <c>HandbookText.L(key, ...)</c> and of <c>HandbookText.Game(gameKey, key)</c>.</summary>
    private void AddKeys(string file, InvocationExpressionSyntax call)
    {
        int index = NameOf(call.Expression) switch { "L" => 0, "Game" => 1, _ => -1 };
        bool inside = call.Ancestors().OfType<ClassDeclarationSyntax>().FirstOrDefault()?.Identifier.ValueText == "HandbookText";
        bool ours = call.Expression is MemberAccessExpressionSyntax access ? NameOf(access.Expression) == "HandbookText" : inside;
        if (index < 0 || !ours || call.ArgumentList.Arguments.Count <= index)
        {
            return;
        }
        foreach (ExpressionSyntax key in TextsIn(call.ArgumentList.Arguments[index].Expression))
        {
            if (key is LiteralExpressionSyntax { Token.Value: string text })
            {
                Keys.Add(text);
            }
            else if (!(inside && key is IdentifierNameSyntax)) // HandbookText hands on its own parameter
            {
                Report(file, key.GetLocation(), key + " is no plain text, so its lang key cannot be found");
            }
        }
    }

    private void FindScreenText(string file, string name, ExpressionSyntax? called, ArgumentListSyntax? arguments)
    {
        bool first = ScreenCalls.Contains(name)
            || (name is "Success" or "Error" or "Deferred" && called is MemberAccessExpressionSyntax access && NameOf(access.Expression) == "TextCommandResult");
        if (arguments is null || (!first && !ScreenCallsWithTheTextLater.Contains(name)))
        {
            return;
        }
        for (int i = 0; i < arguments.Arguments.Count; i++)
        {
            foreach (ExpressionSyntax text in TextsIn(arguments.Arguments[i].Expression).Where(t => IsScreenText(t, first && i == 0)))
            {
                Report(file, text.GetLocation(), name + " shows " + text + " without a lang key");
            }
        }
    }

    private void FindTabNames(string file, BaseObjectCreationExpressionSyntax creation)
    {
        if (creation is not ObjectCreationExpressionSyntax { Initializer: { } initializer, Type: var type } || !NamedOnScreen.Contains(type.ToString()))
        {
            return;
        }
        foreach (ExpressionSyntax text in initializer.Expressions.OfType<AssignmentExpressionSyntax>().Where(a => a.Left.ToString() == "Name")
                     .SelectMany(a => TextsIn(a.Right)).Where(t => IsScreenText(t, true)))
        {
            Report(file, text.GetLocation(), type + ".Name shows " + text + " without a lang key");
        }
    }

    /// <summary>The expressions a value can come from, as far as they stand in the call.</summary>
    private static IEnumerable<ExpressionSyntax> TextsIn(ExpressionSyntax expression) => expression switch
    {
        ParenthesizedExpressionSyntax parenthesized => TextsIn(parenthesized.Expression),
        ConditionalExpressionSyntax choice => TextsIn(choice.WhenTrue).Concat(TextsIn(choice.WhenFalse)),
        SwitchExpressionSyntax choice => choice.Arms.SelectMany(a => TextsIn(a.Expression)),
        BinaryExpressionSyntax both when both.IsKind(SyntaxKind.AddExpression) || both.IsKind(SyntaxKind.CoalesceExpression)
            => TextsIn(both.Left).Concat(TextsIn(both.Right)),
        InvocationExpressionSyntax call when call.Expression.ToString() is "string.Format" or "string.Concat" or "string.Join"
            => call.ArgumentList.Arguments.SelectMany(a => TextsIn(a.Expression)),
        _ => new[] { expression },
    };

    /// <summary>
    /// Whether a literal holds words for the player. Not surely the text (<paramref name="surely"/>: it may be an element key): only with a
    /// space or a capital letter.
    /// </summary>
    private static bool IsScreenText(ExpressionSyntax expression, bool surely)
    {
        if (Text(expression) is not { } text)
        {
            return false;
        }
        text = Tag.Replace(text, "").Replace("EvenBetterHandbook", "", StringComparison.Ordinal);
        return Word.IsMatch(text) && (surely || text.Trim().Contains(' ') || text.Any(char.IsUpper));
    }

    private static string? Text(ExpressionSyntax expression) => expression switch
    {
        LiteralExpressionSyntax { Token.Value: string text } => text,
        InterpolatedStringExpressionSyntax interpolated
            => string.Concat(interpolated.Contents.Select(c => c is InterpolatedStringTextSyntax part ? part.TextToken.ValueText : "{}")),
        _ => null,
    };

    private static string NameOf(ExpressionSyntax expression) => expression switch
    {
        MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
        MemberBindingExpressionSyntax binding => binding.Name.Identifier.ValueText,
        SimpleNameSyntax name => name.Identifier.ValueText,
        _ => "",
    };

    private void Report(string file, Location location, string problem)
        => Problems.Add(file + ":" + (location.GetLineSpan().StartLinePosition.Line + 1) + ": " + problem);
}
