using System.Linq;
using Xunit;

namespace EvenBetterHandbook.Tests.Localization;

/// <summary><see cref="LangSourceScanner"/> on made-up source: it finds the keys, and the texts without one.</summary>
public sealed class LangSourceScannerTests
{
    private static LangSourceScanner Scan(string statements, string className = "A")
    {
        var scanner = new LangSourceScanner();
        scanner.Add("a.cs", "class " + className + " { void M(bool b, string key) {\n" + statements + "\n} }");
        return scanner;
    }

    [Theory]
    [InlineData("HandbookText.L(\"one\");", "one")]
    [InlineData("HandbookText.L(\"one\", 1, \"no key\");", "one")]
    [InlineData("HandbookText.L(b ? \"one\" : \"two\");", "one two")]
    [InlineData("HandbookText.L(key switch { \"x\" => \"one\", _ => \"two\" }, 1);", "one two")]
    [InlineData("HandbookText.Game(\"Game's own key\", \"one\");", "one")]
    [InlineData("Lang.Get(\"evenbetterhandbook:one\");", "one")]
    [InlineData("Lang.Get(\"evenbetterhandbook:scope-\" + key);", "")]
    [InlineData("Other.L(\"one\"); L(\"two\"); // HandbookText.L(\"three\")", "")]
    public void FindsTheKeys(string statements, string keys)
    {
        LangSourceScanner scanner = Scan(statements);
        Assert.Empty(scanner.Problems);
        Assert.Equal(keys, string.Join(" ", scanner.Keys.Order(System.StringComparer.Ordinal)));
    }

    [Fact]
    public void InsideHandbookText_CallsWithoutTheClassName_AndItsOwnParameter()
    {
        LangSourceScanner scanner = Scan("L(\"one\"); L(key); Game(\"x\", \"two\");", "HandbookText");
        Assert.Empty(scanner.Problems);
        Assert.Equal(new[] { "one", "two" }, scanner.Keys.Order(System.StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("HandbookText.L(key);")]
    [InlineData("HandbookText.L(\"one-\" + key);")]
    [InlineData("HandbookText.L($\"one-{key}\");")]
    [InlineData("Lang.Get(\"evenbetterhandbook:new-\" + key);")]
    [InlineData("Lang.Get($\"evenbetterhandbook:{key}\");")]
    [InlineData("this is no C#")]
    public void RefusesAKeyItCannotFind(string statement) => Assert.NotEmpty(Scan(statement).Problems);

    [Theory]
    [InlineData("composer.AddSmallButton(\"Save it\", x);", "AddSmallButton")]
    [InlineData("composer.AddSmallButton(\"save\", x);", "AddSmallButton")] // the first argument is the text, whatever it looks like
    [InlineData("composer.AddToggleButton(b ? \"On\" : HandbookText.L(\"off\"), x);", "AddToggleButton")]
    [InlineData("composer.AddAutoSizeHoverText(key ?? (\"None yet\"), x);", "AddAutoSizeHoverText")]
    [InlineData("composer.AddStaticText(\"Text: \" + key, x);", "AddStaticText")]
    [InlineData("composer.AddDynamicText($\"Page {key}\", x);", "AddDynamicText")]
    [InlineData("composer.AddDynamicText(string.Format(\"{0} pages\", x), x);", "AddDynamicText")]
    [InlineData("composer.AddDialogTitleBar(\"EvenBetterHandbook settings\", x);", "AddDialogTitleBar")]
    [InlineData("composer.GetDynamicText(key)?.SetNewText(\"Done\");", "SetNewText")]
    [InlineData("search.SetPlaceHolderText(\"Search\");", "SetPlaceHolderText")]
    [InlineData("api.ShowChatMessage(\"It failed\");", "ShowChatMessage")]
    [InlineData("api.TriggerIngameError(this, \"code\", \"It failed\");", "TriggerIngameError")]
    [InlineData("api.Input.RegisterHotKey(\"code\", \"Open it\", x);", "RegisterHotKey")]
    [InlineData("command.WithDescription(\"Does it\");", "WithDescription")]
    [InlineData("command.BeginSub(\"x\").WithDesc(\"Does it\");", "WithDesc")]
    [InlineData("Use(TextCommandResult.Success(\"Done\"));", "Success")]
    [InlineData("Use(TextCommandResult.Error(\"It failed\"));", "Error")]
    [InlineData("Use(new GuiElementHoverText(api, \"Some help\", x));", "GuiElementHoverText")]
    [InlineData("Use(new GuiTab { Name = \"Pages\" });", "GuiTab.Name")]
    public void FindsATextWithoutAKey(string statement, string call)
    {
        string problem = Assert.Single(Scan(statement).Problems);
        Assert.StartsWith("a.cs:2: " + call + " shows ", problem);
        Assert.EndsWith(" without a lang key", problem);
    }

    [Theory]
    [InlineData("composer.AddSmallButton(HandbookText.L(\"save\"), x, \"my-button-key\");")]
    [InlineData("composer.AddDynamicText(\"\", x);")]
    [InlineData("composer.AddStaticText(\"...\", x);")]
    [InlineData("composer.AddDialogTitleBar(\"EvenBetterHandbook\", x);")]
    [InlineData("api.ShowChatMessage(HandbookText.L(\"done\", key ?? \"-\"));")]
    [InlineData("command.BeginSubCommand(\"run\").WithExamples(\".ebh debug comparepages run 1000\");")]
    [InlineData("logger.Error(\"Command failed: {0}\", x);")]
    [InlineData("Use(new Thread(x) { Name = \"EvenBetterHandbook pages\" });")]
    [InlineData("Use(new GuiTab { Name = HandbookText.L(\"pages\") });")]
    [InlineData("string text = \"Some text\";")]
    public void LeavesAloneWhatIsNoText(string statement) => Assert.Empty(Scan(statement).Problems);
}
