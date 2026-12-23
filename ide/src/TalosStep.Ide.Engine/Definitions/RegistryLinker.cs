using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using TalosStep.Ide.Protocol;

namespace TalosStep.Ide.Engine.Definitions;

/// <summary>
/// Joins the facts of all files into registries. A registry holds the definitions made on it, plus the ones of the methods that
/// created it and of the methods that received it.
/// </summary>
internal sealed class RegistryLinker
{
    private readonly ILookup<string, RegistrySource> flows;
    private readonly Dictionary<string, Node> nodes = [];
    private readonly Func<string, StepPattern?> compile;

    private RegistryLinker(SourceFacts facts, Func<string, StepPattern?> compile)
    {
        this.compile = compile;
        flows = facts.Flows.SelectMany(flow => flow.Values, (flow, value) => (flow.Target, value))
            .ToLookup(pair => pair.Target, pair => pair.value);
    }

    /// <param name="framework">The target framework of the facts.</param>
    /// <param name="facts">The facts of all files.</param>
    /// <param name="compile">Creates a pattern, or returns null when it is not valid.</param>
    public static TargetBindings Link(string framework, SourceFacts facts, Func<string, StepPattern?> compile) =>
        new RegistryLinker(facts, compile).Run(framework, facts);

    private static IEnumerable<Node> Closure(Node start)
    {
        HashSet<Node> visited = [start];
        Queue<Node> pending = new(visited);
        while (pending.TryDequeue(out Node? node))
        {
            yield return node;
            foreach (Node next in node.Includes.Where(visited.Add))
            {
                pending.Enqueue(next);
            }
        }
    }

    /// <summary>A parameter or an unknown expression matters only when the project adds definitions to it.</summary>
    private static bool IsUseful(Node node) =>
        node.Source is CreatedRegistry or ReturnedRegistry || Closure(node).Any(part => part.Definitions.Count > 0);

    /// <summary>A call that adds nothing is the registry that the method created.</summary>
    private static Node Simplify(Node node)
    {
        HashSet<Node> visited = [];
        while (node is { Source: ReturnedRegistry, Definitions.Count: 0, IsOpen: false, Includes.Count: 1 } && visited.Add(node))
        {
            node = node.Includes.First();
        }

        return node;
    }

    private TargetBindings Run(string framework, SourceFacts facts)
    {
        foreach (DefinitionFact definition in facts.Definitions)
        {
            StepDefinition item = Create(definition.Info);
            foreach (Node node in Resolve(definition.Receiver))
            {
                node.Definitions.Add(item);
            }
        }

        foreach (ArgumentFact argument in facts.Arguments)
        {
            foreach (Node node in Resolve(argument.Values))
            {
                node.IsOpen |= argument.Parameter is null;
                if (argument.Parameter is not null)
                {
                    node.Includes.Add(NodeOf(argument.Parameter));
                }
            }
        }

        // A registry without definitions is still one, because the first step has to go somewhere.
        foreach (CreatedRegistry created in facts.Flows.SelectMany(flow => flow.Values).OfType<CreatedRegistry>())
        {
            NodeOf(created);
        }

        // Resolve every suite before simplifying, because it can add nodes.
        (SuiteFact Fact, ImmutableArray<Node> Nodes)[] uses = [.. facts.Suites.Select(suite => (suite, Resolve(suite.Values)))];
        Dictionary<Node, Registry> registries = [];
        ImmutableDictionary<string, Registry>.Builder suites = ImmutableDictionary.CreateBuilder<string, Registry>();
        foreach (var suite in uses.GroupBy(use => use.Fact.ClassName))
        {
            // The registry that runs the case decides. The others in the class may only help to build it.
            Node[] bound = Candidates(suite.Where(use => use.Fact.IsBound));
            Node[] candidates = bound.Length > 0 ? bound : Candidates(suite);
            if (candidates is [var only])
            {
                suites.Add(suite.Key, RegistryOf(only));
            }
        }

        HashSet<Node> included = [.. nodes.Values.SelectMany(node => node.Includes)];
        foreach (Node node in nodes.Values.Where(node => !included.Contains(node) && IsUseful(node)).Select(Simplify).ToArray())
        {
            RegistryOf(node);
        }

        return new TargetBindings(
            framework,
            [
                .. registries.Values
                    .OrderBy(item => item.Info.Position.Path, StringComparer.Ordinal)
                    .ThenBy(item => item.Info.Position.Line)
                    .ThenBy(item => item.Info.Position.Column),
            ],
            suites.ToImmutable());

        Registry RegistryOf(Node node)
        {
            if (!registries.TryGetValue(node, out Registry? registry))
            {
                Node[] parts = [.. Closure(node)];
                registry = new Registry(
                    node.Source.Position,
                    node.Source.ContextType,
                    !parts.Any(part => part.IsOpen),
                    [.. parts.SelectMany(part => part.Definitions).Distinct()]);
                registries.Add(node, registry);
            }

            return registry;
        }
    }

    private static Node[] Candidates(IEnumerable<(SuiteFact Fact, ImmutableArray<Node> Nodes)> uses) =>
        [.. uses.SelectMany(use => use.Nodes).Where(node => node.Source is not ParameterRegistry).Select(node => Simplify(node)).Distinct()];

    private StepDefinition Create(DefinitionInfo info)
    {
        if (info is not { Form: DefinitionForm.Pattern, Text: { } text })
        {
            return new StepDefinition(info, null);
        }

        StepPattern? pattern = compile(text);
        return new StepDefinition(
            pattern is not null ? info : new DefinitionInfo
            {
                Position = info.Position,
                Form = info.Form,
                Status = DefinitionStatus.InvalidPattern,
                Text = info.Text,
                IsConditional = info.IsConditional,
                Command = info.Command,
            },
            pattern);
    }

    private ImmutableArray<Node> Resolve(ImmutableArray<RegistrySource> sources)
    {
        HashSet<Node> result = [];
        HashSet<string> visiting = [];
        foreach (RegistrySource source in sources)
        {
            Resolve(source, visiting, result);
        }

        return [.. result];
    }

    private void Resolve(RegistrySource source, HashSet<string> visiting, HashSet<Node> result)
    {
        switch (source)
        {
            case StoredRegistry when flows.Contains(source.Id):
                // A variable that is assigned from itself adds nothing.
                if (visiting.Add(source.Id))
                {
                    foreach (RegistrySource value in flows[source.Id])
                    {
                        Resolve(value, visiting, result);
                    }

                    visiting.Remove(source.Id);
                }

                break;
            case ReturnedRegistry call when flows.Contains(call.Member):
                ResolveCall(call, visiting, result);
                break;
            case CreatedRegistry or ParameterRegistry:
                result.Add(NodeOf(source));
                break;
            default:
                Node unknown = NodeOf(source);
                unknown.IsOpen = true;
                result.Add(unknown);
                break;
        }
    }

    private void ResolveCall(ReturnedRegistry call, HashSet<string> visiting, HashSet<Node> result)
    {
        if (!visiting.Add(call.Member))
        {
            return;
        }

        foreach (RegistrySource value in flows[call.Member])
        {
            HashSet<Node> returned = [];
            Resolve(value, visiting, returned);
            foreach (Node node in returned)
            {
                if (node.Source is ParameterRegistry && call.Arguments.TryGetValue(node.Source.Id, out ImmutableArray<RegistrySource> passed))
                {
                    // The method returns what it received, as a fluent extension method does.
                    foreach (RegistrySource argument in passed)
                    {
                        Resolve(argument, visiting, result);
                    }
                }
                else if (value is StoredRegistry { IsShared: true })
                {
                    result.Add(node);
                }
                else
                {
                    Node fresh = NodeOf(call);
                    fresh.Includes.Add(node);
                    result.Add(fresh);
                }
            }
        }

        visiting.Remove(call.Member);
    }

    private Node NodeOf(RegistrySource source)
    {
        if (!nodes.TryGetValue(source.Id, out Node? node))
        {
            node = new Node(source);
            nodes.Add(source.Id, node);
        }

        return node;
    }

    private sealed class Node(RegistrySource source)
    {
        public RegistrySource Source { get; } = source;

        /// <summary>True when code without source may add definitions.</summary>
        public bool IsOpen { get; set; }

        public List<StepDefinition> Definitions { get; } = [];

        public HashSet<Node> Includes { get; } = [];
    }
}
