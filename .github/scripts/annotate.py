"""Shows the results of a run as annotations, which anyone can read without downloading the reports.

annotate.py tests <folder>      the failed tests of every .trx file, the coverage gaps and the measurements
annotate.py build <log>         the errors of a build
annotate.py gaps <folder>       the lines of the inspector and of the part inside Visual Studio that no test of this run reached
annotate.py failures <folder>   the failed tests in the .out files of the programs
annotate.py end <log>           the last lines of a program, which say where it stopped
"""
import glob
import json
import os
import re
import sys
import xml.etree.ElementTree as tree


def show(level, title, lines, longest=600):
    """One annotation holds many lines, because GitHub shows only ten for each step."""
    text, parts = "", []
    for line in lines:
        line = " ".join(line.split())[:longest]
        if len(text) + len(line) > 3500:
            parts.append(text)
            text = ""
        text += line + "\n"
    for part in [*parts, text][:9]:
        if part:
            part = part.replace("%", "%25").replace("\r", "").replace("\n", "%0A")
            print(f"::{level} title={title}::{part}")


def read(path):
    """The nodes of a report. A program that stopped can leave one that is not complete."""
    try:
        return list(tree.parse(path).iter())
    except (tree.ParseError, OSError) as error:
        show("warning", "Report that cannot be read", [f"{os.path.basename(path)}: {error}"])
        return []


def tests(folder):
    failed, measured, totals = [], [], []
    for path in sorted(glob.glob(os.path.join(folder, "**", "*.trx"), recursive=True)):
        results = [node for node in read(path) if node.tag.endswith("UnitTestResult")]
        outcomes = [node.get("outcome") for node in results]
        totals.append(f"{os.path.basename(path)}: " + ", ".join(f"{name} {outcomes.count(name)}" for name in sorted(set(outcomes))))
        for node in results:
            texts = {child.tag.split("}")[-1]: child.text or "" for child in node.iter()}
            measured += re.findall(r"(?:PERFORMANCE|LONG USE)[^\n]*", texts.get("StdOut", ""))
            if node.get("outcome") == "Failed":
                place = re.search(r"[\w.]+\.cs:(?:line )?\d+", texts.get("StackTrace", ""))
                failed.append(f"{node.get('testName')} | {texts.get('Message', '')[:450]} | {place[0] if place else ''}")
    show("notice", "Tests", totals or ["No results."])
    show("notice", "Measurements", measured)
    show("error", "Failed tests", failed)
    for path in glob.glob(os.path.join(folder, "**", "module-coverage.json"), recursive=True):
        with open(path, encoding="utf-8-sig") as file:
            modules = json.load(file)["modules"]
        show("notice", "Coverage", [f"{item['module']}: {item['status']}, lines {item['coveredLines']}/{item['lines']}, branches {item['coveredBranches']}/{item['branches']}" for item in modules])
        show("error", "Coverage gaps", [json.dumps(gap) for item in modules if item["isGated"] for gap in item["gaps"]])
        measured = {item["module"] for item in modules if not item["isGated"]}
        show("warning", "Lines without a test", uncovered(folder, measured))


def gaps(folder):
    show("warning", "Lines without a test", uncovered(folder, {"TalosStep.Ide.Inspector", "TalosStep.VisualStudio.InProc"}))


def uncovered(folder, modules):
    """The report of the framework lists the gaps only for the modules that need 100%. This lists them for the others."""
    lines = {}
    for path in glob.glob(os.path.join(folder, "**", "*.cobertura.xml"), recursive=True):
        for package in (node for node in read(path) if node.tag == "package"):
            name = re.sub(r"\.(dll|exe)$", "", package.get("name"))
            if name not in modules:
                continue
            for source in package.iter("class"):
                file = re.split(r"[\\/]", source.get("filename"))[-1]
                for line in source.iter("line"):
                    branches = re.search(r"\((\d+)/(\d+)\)", line.get("condition-coverage") or "")
                    covered, total = (int(branches[1]), int(branches[2])) if branches else (0, 0)
                    old = lines.setdefault((name, file), {}).get(int(line.get("number")), (0, 0, 0))
                    lines[name, file][int(line.get("number"))] = (max(old[0], int(line.get("hits"))), max(old[1], covered), max(old[2], total))
    texts = []
    # What the compiler generates is not our code. The report of all systems counts it apart.
    lines = {key: found for key, found in lines.items() if not key[1].endswith(".g.cs")}
    for (name, file), found in sorted(lines.items()):
        missing = [f"{number}" if not hits else f"{number} ({covered}/{total})" for number, (hits, covered, total) in sorted(found.items()) if not hits or covered < total]
        if missing:
            texts.append(f"{name} {file}: " + ", ".join(missing))
    return texts


def build(path):
    with open(path, encoding="utf-8", errors="replace") as file:
        show("error", "Build", sorted({line.strip() for line in file if re.search(r"\berror\b.*:", line)}))


def end(path):
    with open(path, encoding="utf-8", errors="replace") as file:
        show("notice", "Last lines of " + os.path.basename(path), [line for line in file if line.strip()][-40:], 300)


def failures(folder):
    """The failed tests in the output of the programs, because a program that stopped leaves no complete report."""
    found = []
    for path in sorted(glob.glob(os.path.join(folder, "*.out"))):
        with open(path, encoding="utf-8", errors="replace") as file:
            lines = [re.sub(r"\x1b\[[0-9;]*m", "", line).strip() for line in file]
        name, block = os.path.basename(path), None
        for line in lines:
            if re.match(r"(passed|skipped) \S|In process file|Test run summary|Unhandled exception|Exit code|No end after", line):
                block = None
            if re.match(r"failed \S|Unhandled exception|Exit code|No end after|Stack overflow|Fatal error", line):
                block = [name + ": " + line]
                found.append(block)
            elif block and line and len(block) < 14 and "Microsoft.VisualStudio.TestPlatform" not in line:
                block.append(line)
    show("notice", "What the programs said", [" | ".join(block) for block in found], 1600)


if __name__ == "__main__":
    {"tests": tests, "build": build, "end": end, "gaps": gaps, "failures": failures}[sys.argv[1]](sys.argv[2])
