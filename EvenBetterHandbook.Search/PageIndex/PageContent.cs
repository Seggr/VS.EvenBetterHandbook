using System;
using System.Collections.Generic;
using System.Linq;

namespace EvenBetterHandbook.PageIndex;

/// <summary>
/// What one component of a handbook page shows, as plain text (pure; made by the runtime's page content reader). Two components with equal
/// fields show the same thing.
/// </summary>
/// <param name="Section">The part of vanilla's page builder that added it (<see cref="PageSections"/>).</param>
/// <param name="Kind">What it is: <c>text</c>, <c>link</c>, <c>stacks</c>, <c>grid</c>, ...</param>
/// <param name="Text">Its text and fixed properties.</param>
/// <param name="Parts">What it cycles through (stacks, recipes), in order.</param>
internal sealed record PageComponent(string Section, string Kind, string Text, IReadOnlyList<string> Parts)
{
    public PageComponent(string section, string kind, string text)
        : this(section, kind, text, Array.Empty<string>())
    {
    }

    /// <summary>By content: the parts compare one by one.</summary>
    public bool Equals(PageComponent? other)
        => other is not null
            && string.Equals(Section, other.Section, StringComparison.Ordinal)
            && string.Equals(Kind, other.Kind, StringComparison.Ordinal)
            && string.Equals(Text, other.Text, StringComparison.Ordinal)
            && Parts.SequenceEqual(other.Parts, StringComparer.Ordinal);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Section, StringComparer.Ordinal);
        hash.Add(Kind, StringComparer.Ordinal);
        hash.Add(Text, StringComparer.Ordinal);
        foreach (string part in Parts)
        {
            hash.Add(part, StringComparer.Ordinal);
        }
        return hash.ToHashCode();
    }
}

/// <summary>One composed page: its components in page order, or why it could not be composed (pure).</summary>
/// <param name="Components">The components; empty when <paramref name="Error"/> is set.</param>
/// <param name="Error">What the page builder threw (type and message), else null. The same error on both sides is the same outcome.</param>
internal sealed record PageContent(IReadOnlyList<PageComponent> Components, string? Error = null)
{
    /// <summary>A page whose builder threw <paramref name="error"/>.</summary>
    public static PageContent Failed(string error) => new(Array.Empty<PageComponent>(), error);
}

/// <summary>The names of the parts of vanilla's page builder besides its section methods (pure).</summary>
internal static class PageSections
{
    /// <summary>Vanilla's loop over every handbook stack between its first two sections (fuels, molds, block drops).</summary>
    public const string StackLoop = "(stack loop)";

    /// <summary>Whatever no section method added or spent.</summary>
    public const string Other = "(other)";

    /// <summary>A page that could not be composed.</summary>
    public const string Error = "(error)";

    /// <summary>The order of the page's components across its sections.</summary>
    public const string Order = "(page order)";
}
