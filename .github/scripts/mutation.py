"""Adds the parts of the mutation campaign and checks the score.

mutation.py <folder with the parts> <number of parts> <equivalents.json> <root of ide> <output.json> <folder for the badge>

A change that survives must be killed by a new test, or be in the file of equivalent changes with the reason why no test can see it. The score
counts them apart and never as killed. An entry that matches nothing is an error, so the file cannot grow old.
"""
import collections
import glob
import json
import os
import re
import sys

import annotate
import coverage

DETECTED = ("Killed", "Timeout")


def main(folder, parts, equivalents, root, output, badges):
    paths = sorted(glob.glob(os.path.join(folder, "*", "mutation-summary.json")))
    mutants, outcomes, partial = {}, collections.defaultdict(list), len(paths) != int(parts)
    for path in paths:
        with open(path, encoding="utf-8-sig") as file:
            summary = json.load(file)
        with open(os.path.join(os.path.dirname(path), "mutants.json"), encoding="utf-8-sig") as file:
            inventory = json.load(file)["mutants"]
        partial |= summary["partial"]
        left = {item["mutantId"]: item["outcome"] for item in summary["results"]}
        for item in inventory:
            mutants[item["id"]] = item
            # The summary lists everything that was not killed.
            outcomes[item["id"]].append(left.get(item["id"], "Killed"))
    with open(equivalents, encoding="utf-8") as file:
        known = {(item["file"], item["code"], item["change"]): item for item in json.load(file)}

    used, results, modules = set(), [], collections.defaultdict(collections.Counter)
    sources = {}
    for key, item in sorted(mutants.items(), key=lambda pair: (pair[1]["file"], pair[1]["line"])):
        # One system can see a change that another one cannot, because each one runs its own side of the code.
        outcome = min(outcomes[key], key=lambda name: ("Killed", "Timeout", "InfrastructureError", "Survived", "NoCoverage", "EquivalentSuspected", "Invalid").index(name))
        if item["file"] not in sources:
            with open(os.path.join(root, item["file"]), encoding="utf-8-sig") as file:
                sources[item["file"]] = file.read().split("\n")
        code = sources[item["file"]][item["line"] - 1].strip()
        entry = (item["file"], code, item["alteration"])
        if outcome not in (*DETECTED, "Invalid", "EquivalentSuspected") and entry in known:
            used.add(entry)
            outcome = "Equivalent"
        modules[item["module"]][outcome] += 1
        if outcome not in (*DETECTED, "Invalid", "EquivalentSuspected"):
            results.append({"file": item["file"], "line": item["line"], "change": item["alteration"], "outcome": outcome, "code": code})

    lines = []
    for name, counts in [*sorted(modules.items()), ("Total", sum(modules.values(), collections.Counter()))]:
        valid = sum(counts.values()) - counts["Invalid"] - counts["EquivalentSuspected"] - counts["Equivalent"]
        detected = sum(counts[item] for item in DETECTED)
        percent = 100 * detected / max(valid, 1)
        lines.append(f"{name}: {detected}/{valid} = {coverage.shorten(percent)} | " + ", ".join(f"{key} {value}" for key, value in sorted(counts.items())))
    annotate.show("notice", "Mutation", [*lines, f"PARTIAL, with {len(paths)} of {parts} parts, so this is not a result." if partial else "Complete."])
    rows = collections.defaultdict(list)
    for item in results:
        if item["outcome"] != "Equivalent":
            rows[item["outcome"][:4] + " " + re.sub(r"^src/TalosStep\.(Ide\.)?", "", item["file"])].append(f"{item['line']} {item['change'][:26]}")
    annotate.show("warning", "Mutants to read", [f"{name}: " + "; ".join(changes) for name, changes in sorted(rows.items())], 3400)
    # The total is the last one of the loop.
    coverage.write(badges, "mutation", "mutation score", coverage.shorten(percent) + (" (partial)" if partial else ""), "lightgrey" if partial else coverage.color_of(percent))
    stale = [" | ".join(entry) for entry in known if entry not in used]
    annotate.show("error", "Equivalent changes that match nothing", stale)
    with open(output, "w", encoding="utf-8") as file:
        json.dump({"partial": partial, "modules": {name: dict(counts) for name, counts in modules.items()}, "results": results}, file, indent=1)
    return 1 if partial or stale or not mutants or rows else 0


if __name__ == "__main__":
    sys.exit(main(*sys.argv[1:]))
