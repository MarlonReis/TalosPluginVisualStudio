using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.Extensibility.UI;

namespace TalosStep.VisualStudio.Shell;

/// <summary>
/// Changes a list into another one with few messages to Visual Studio. A line that stays keeps its object, so the list keeps the selection
/// and the position.
/// </summary>
internal static class RowSync
{
    public static void Apply<TRow, TNode>(
        ObservableList<TRow> rows,
        IReadOnlyList<TNode> nodes,
        Func<TRow, string> keyOfRow,
        Func<TNode, string> keyOfNode,
        Func<TNode, TRow> create,
        Action<TRow, TNode> update)
        where TRow : class
    {
        HashSet<string> wanted = [.. nodes.Select(keyOfNode)];
        for (int last = rows.Count - 1; last >= 0; last--)
        {
            int start = last + 1;
            while (start > 0 && !wanted.Contains(keyOfRow(rows[start - 1])))
            {
                start--;
            }

            if (start <= last)
            {
                rows.RemoveRange(start, last - start + 1);
                last = start;
            }
        }

        Dictionary<string, TRow> known = rows.ToDictionary(keyOfRow);
        for (int index = 0; index < nodes.Count;)
        {
            if (known.TryGetValue(keyOfNode(nodes[index]), out TRow? row))
            {
                if (rows[index] != row)
                {
                    rows.Remove(row);
                    rows.Insert(index, row);
                }

                update(row, nodes[index]);
                index++;
                continue;
            }

            TRow[] added = [.. nodes.Skip(index).TakeWhile(node => !known.ContainsKey(keyOfNode(node))).Select(create)];
            rows.InsertRange(index, added.AsEnumerable());
            index += added.Length;
        }
    }
}
