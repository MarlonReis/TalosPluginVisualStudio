using System.Collections.Generic;
using System.Collections.Immutable;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Definitions;

/// <summary>Where the value of an expression of type <c>Bindings&lt;T&gt;</c> comes from.</summary>
/// <param name="Id">Identifies the object or the variable. Two expressions with the same ID have the same value.</param>
/// <param name="Position">The place of the expression. It is always in the file that the facts describe.</param>
/// <param name="ContextType">The name of <c>T</c>.</param>
internal abstract record RegistrySource(string Id, SourcePosition Position, string ContextType);

/// <summary><c>new Bindings&lt;T&gt;()</c>.</summary>
internal sealed record CreatedRegistry(string Id, SourcePosition Position, string ContextType)
    : RegistrySource(Id, Position, ContextType);

/// <summary>A local variable, field or property that keeps its value.</summary>
/// <param name="IsShared">True for a field or a property. Every method that returns it returns the same object.</param>
internal sealed record StoredRegistry(string Id, SourcePosition Position, string ContextType, bool IsShared)
    : RegistrySource(Id, Position, ContextType);

/// <summary>A parameter. Its definitions belong to every registry that callers pass.</summary>
internal sealed record ParameterRegistry(string Id, SourcePosition Position, string ContextType)
    : RegistrySource(Id, Position, ContextType);

/// <summary>The result of a method or of a property with a body. Each call can create another object.</summary>
/// <param name="Member">The ID of the member, used to find what it returns.</param>
/// <param name="Arguments">The registries passed to each parameter.</param>
internal sealed record ReturnedRegistry(
    string Id,
    SourcePosition Position,
    string ContextType,
    string Member,
    ImmutableDictionary<string, ImmutableArray<RegistrySource>> Arguments)
    : RegistrySource(Id, Position, ContextType);

/// <summary>An expression that the analysis does not follow.</summary>
internal sealed record UnknownRegistry(string Id, SourcePosition Position, string ContextType)
    : RegistrySource(Id, Position, ContextType);

/// <summary>A call to <c>Define</c> or <c>DefineAsync</c>.</summary>
internal sealed record DefinitionFact(ImmutableArray<RegistrySource> Receiver, DefinitionInfo Info);

/// <summary>A value stored in a variable or returned by a member.</summary>
internal sealed record FlowFact(string Target, ImmutableArray<RegistrySource> Values);

/// <summary>A registry passed to a parameter, or to code without source when <paramref name="Parameter"/> is null.</summary>
internal sealed record ArgumentFact(ParameterRegistry? Parameter, ImmutableArray<RegistrySource> Values);

/// <summary>A registry named inside a suite class.</summary>
/// <param name="IsBound">True when the class calls <c>Bind</c> or <c>Resolve</c> on it.</param>
internal sealed record SuiteFact(string ClassName, bool IsBound, ImmutableArray<RegistrySource> Values);

/// <summary>
/// What one or more C# files say about registries. The facts of a file only depend on its own text and on the declarations of the
/// other files.
/// </summary>
internal sealed class SourceFacts
{
    public List<DefinitionFact> Definitions { get; } = [];

    public List<FlowFact> Flows { get; } = [];

    public List<ArgumentFact> Arguments { get; } = [];

    public List<SuiteFact> Suites { get; } = [];

    public static SourceFacts Join(IEnumerable<SourceFacts> parts)
    {
        SourceFacts result = new();
        foreach (SourceFacts part in parts)
        {
            result.Definitions.AddRange(part.Definitions);
            result.Flows.AddRange(part.Flows);
            result.Arguments.AddRange(part.Arguments);
            result.Suites.AddRange(part.Suites);
        }

        return result;
    }
}
