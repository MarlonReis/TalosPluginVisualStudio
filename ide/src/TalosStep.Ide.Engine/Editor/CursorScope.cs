using System.Collections.Generic;
using TalosStep.Gherkin;
using TalosStep.Ide.Engine.Features;

namespace TalosStep.Ide.Engine.Editor;

/// <summary>What the lines above the cursor allow. It accepts a file that is still incomplete.</summary>
internal sealed class CursorScope
{
    private bool hasTags;
    private bool isBackgroundAllowed;
    private bool hasSteps;

    private CursorScope()
    {
    }

    /// <summary>The last declaration above the cursor, or null before the feature.</summary>
    public TokenKind? Section { get; private set; }

    /// <summary>The line of the outline that the cursor is in, or null.</summary>
    public int? Outline { get; private set; }

    /// <summary>The line of the step just above the cursor, when only ignored lines are between them.</summary>
    public int? StepAbove { get; private set; }

    public bool AllowsSteps => !hasTags && Section is TokenKind.Background or TokenKind.Scenario or TokenKind.Outline;

    public static CursorScope Read(FeatureLines lines, int line)
    {
        CursorScope scope = new();
        for (int index = 0; index < line; index++)
        {
            if (!lines.IsIgnored(index))
            {
                scope.Add(index, lines.IsInDocString(index) ? TokenKind.DocString : lines.Kind(index));
            }
        }

        if (lines.Kind(line) == TokenKind.Outline)
        {
            scope.Outline = line;
        }

        return scope;
    }

    public bool Allows(TokenKind header) => header switch
    {
        TokenKind.Feature => Section is null,
        TokenKind.Background => Section is not null && isBackgroundAllowed && !hasTags,
        TokenKind.Examples => Outline is not null && hasSteps,
        _ => Section is not null,
    };

    private void Add(int index, TokenKind kind)
    {
        StepAbove = kind == TokenKind.Step ? index : null;
        hasTags = kind == TokenKind.Tags;
        switch (kind)
        {
            case TokenKind.Feature or TokenKind.Rule:
                Enter(kind, null);
                isBackgroundAllowed = true;
                break;
            case TokenKind.Background or TokenKind.Scenario:
                Enter(kind, null);
                isBackgroundAllowed = false;
                break;
            case TokenKind.Outline:
                Enter(kind, index);
                isBackgroundAllowed = false;
                break;
            case TokenKind.Examples:
                Section = kind;
                break;
            case TokenKind.Step:
                hasSteps = true;
                break;
        }
    }

    private void Enter(TokenKind kind, int? outline)
    {
        Section = kind;
        Outline = outline;
        hasSteps = false;
    }
}
