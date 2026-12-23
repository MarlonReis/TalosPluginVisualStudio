"""Shows the results of a run as annotations, which anyone can read without downloading the reports.

annotate.py tests <folder>      the failed tests of every .trx file, the coverage gaps and the measurements
annotate.py build <log>         the errors of a build
annotate.py mutation <summary>  the totals and the mutants that survived
"""
import glob
import json
import os
import re
import sys
import xml.etree.ElementTree as tree


def show(level, title, lines):
    """One annotation holds many lines, because GitHub shows only ten for each step."""
    text, parts = "", []
    for line in lines:
        line = " ".join(line.split())[:600]
        if len(text) + len(line) > 3500:
            parts.append(text)
            text = ""
        text += line + "\n"
    for part in [*parts, text][:9]:
        if part:
            part = part.replace("%", "%25").replace("\r", "").replace("\n", "%0A")
            print(f"::{level} title={title}::{part}")


def tests(folder):
    failed, measured, totals = [], [], []
    for path in sorted(glob.glob(os.path.join(folder, "**", "*.trx"), recursive=True)):
        results = [node for node in tree.parse(path).iter() if node.tag.endswith("UnitTestResult")]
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


def build(path):
    with open(path, encoding="utf-8", errors="replace") as file:
        show("error", "Build", sorted({line.strip() for line in file if re.search(r"\berror\b.*:", line)}))


def mutation(path):
    with open(path, encoding="utf-8") as file:
        summary = json.load(file)
    show("notice", "Mutation", [
        f"Generated {summary['generated']}, executed {summary['executed']}, partial {summary['partial']}",
        *[f"{name}: " + ", ".join(f"{key} {value}" for key, value in counts.items()) for name, counts in summary["modules"].items()]])
    rows = {}
    for item in summary["results"]:
        if item["outcome"] in ("Survived", "NoCoverage", "InfrastructureError"):
            name = item["sourceFile"].replace("src/TalosStep.Ide.", "")
            rows.setdefault((item["outcome"], name), []).append(f"{item['line']} {item['alteration'][:40]}")
    show("warning", "Mutants to read", [f"{outcome} {name}: " + "; ".join(changes) for (outcome, name), changes in sorted(rows.items())])


if __name__ == "__main__":
    {"tests": tests, "build": build, "mutation": mutation}[sys.argv[1]](sys.argv[2])
