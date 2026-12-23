"""Adds the coverage and the tests of all systems, and writes the badges.

coverage.py <folder with one folder for each system> <root of ide> <folder for the badges>

Some code only runs on Windows and some only outside of it, so no single run reaches everything. A folder with "windows" in its name is a run
on Windows.
"""
import collections
import glob
import json
import os
import re
import sys
import xml.etree.ElementTree as tree

import annotate

SYSTEM = "OperatingSystem.IsWindows()"


def main(folder, root, badges):
    with open(os.path.join(root, "production.json"), encoding="utf-8-sig") as file:
        modules = [name for name, kind in json.load(file).items() if kind in ("production", "measured")]
    lines, tests = read(folder, modules)
    totals, report, gaps = [0, 0, 0, 0], [], collections.defaultdict(list)
    generated = {key: found for key, found in lines.items() if key[1].endswith(".g.cs")}
    lines = {key: found for key, found in lines.items() if key not in generated}
    for module in modules:
        counts = [0, 0, 0, 0]
        for (name, file, number), found in sorted(lines.items()):
            if name != module:
                continue
            covered, total = max(item["covered"] for item in found), max(item["total"] for item in found)
            # The answer never changes on one system, so a run on Windows takes one side and a run outside of it takes the other one.
            if covered < total and SYSTEM in line_of(root, module, file, number) and len({item["windows"] for item in found if item["hits"]}) == 2:
                covered += 1
            is_hit = any(item["hits"] for item in found)
            counts = [counts[0] + is_hit, counts[1] + 1, counts[2] + covered, counts[3] + total]
            if not is_hit or covered < total:
                gaps[f"{module} {file}"].append(f"{number}" if not is_hit else f"{number} ({covered}/{total})")
        totals = [old + new for old, new in zip(totals, counts)]
        report.append(f"{module}: " + (text_of(counts) if counts[1] else "Pending, no report"))
    is_complete = all(any(key[0] == module for key in lines) for module in modules)
    annotate.show("notice", "Coverage of all systems", [
        *report, f"Total: {text_of(totals)}",
        f"Not in the total, because the compiler generates it: lines {sum(any(item['hits'] for item in found) for found in generated.values())}/{len(generated)}",
    ])
    annotate.show("warning", "Lines that no system reaches", [f"{name}: " + ", ".join(numbers) for name, numbers in gaps.items()], 3400)

    outcomes = {name: "Failed" if "Failed" in found else "Passed" if "Passed" in found else "Skipped" for name, found in tests.items()}
    counts = collections.Counter(outcomes.values())
    summary = ", ".join(f"{counts[name]} {name.lower()}" for name in ("Passed", "Failed", "Skipped") if counts[name])
    annotate.show("notice", "Tests of all systems", [summary or "No results.", *[f"{outcome}: {name}" for name, outcome in sorted(outcomes.items()) if outcome != "Passed"]])

    percent = 100 * (totals[0] + totals[2]) / max(totals[1] + totals[3], 1)
    write(badges, "coverage", "coverage", shorten(percent) if is_complete else f"{shorten(percent)} (partial)", color_of(percent) if is_complete else "lightgrey")
    write(badges, "tests", "tests", summary or "no results", "red" if counts["Failed"] or not counts["Passed"] else "brightgreen")
    with open(os.path.join(root, "Directory.Build.props"), encoding="utf-8-sig") as file:
        write(badges, "version", "version", re.search(r"<Version>(.*?)</Version>", file.read())[1] + " preview", "blue")
    return 0


def read(folder, modules):
    lines, tests = collections.defaultdict(list), collections.defaultdict(set)
    for system in sorted(os.listdir(folder)):
        for path in sorted(glob.glob(os.path.join(folder, system, "**", "*.cobertura.xml"), recursive=True)):
            for package in tree.parse(path).iter("package"):
                name = re.sub(r"\.(dll|exe)$", "", package.get("name"))
                if name not in modules:
                    continue
                for source in package.iter("class"):
                    parts = re.split(r"[\\/]", source.get("filename"))
                    file = "/".join(parts[len(parts) - parts[::-1].index(name):]) if name in parts else parts[-1]
                    if file.startswith("obj/"):
                        continue
                    for line in source.iter("line"):
                        branches = re.search(r"\((\d+)/(\d+)\)", line.get("condition-coverage") or "")
                        lines[name, file, int(line.get("number"))].append({
                            "windows": "windows" in system, "hits": int(line.get("hits")) > 0,
                            "covered": int(branches[1]) if branches else 0, "total": int(branches[2]) if branches else 0,
                        })
        for path in sorted(glob.glob(os.path.join(folder, system, "**", "*.trx"), recursive=True)):
            document = tree.parse(path)
            classes = {node.get("id"): next(all_of(node, "TestMethod")).get("className") for node in all_of(document, "UnitTest")}
            for node in all_of(document, "UnitTestResult"):
                tests[f"{classes.get(node.get('testId'), '')}.{node.get('testName')}"].add(node.get("outcome"))
    return lines, tests


def all_of(node, name):
    return (item for item in node.iter() if item.tag.split("}")[-1] == name)


def line_of(root, module, file, number):
    path = os.path.join(root, "src", module, file)
    if not os.path.exists(path):
        return ""
    with open(path, encoding="utf-8-sig") as source:
        return source.read().split("\n")[number - 1]


def text_of(counts):
    return f"lines {counts[0]}/{counts[1]}, branches {counts[2]}/{counts[3]}"


def shorten(percent):
    """Never rounds up, so 100% is only shown when nothing is missing."""
    return "100%" if percent == 100 else f"{int(percent * 100) / 100:.2f}%"


def color_of(percent):
    return "brightgreen" if percent == 100 else "green" if percent >= 95 else "yellow" if percent >= 80 else "red"


def write(folder, name, label, message, color):
    """The format of the endpoint badges of shields.io."""
    os.makedirs(folder, exist_ok=True)
    with open(os.path.join(folder, name + ".json"), "w", encoding="utf-8") as file:
        json.dump({"schemaVersion": 1, "label": label, "message": message, "color": color}, file)


if __name__ == "__main__":
    sys.exit(main(*sys.argv[1:]))
