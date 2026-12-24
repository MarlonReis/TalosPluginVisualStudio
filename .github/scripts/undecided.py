"""Tries the mutants again that ended without a decision, and writes the new outcomes into the summary of the campaign.

undecided.py pick <summary> <output>: writes the mutants with an infrastructure error. The exit code is 1 when there are none.
undecided.py merge <summary> <summary of the second try>

Such an error means that a test failed once and not again, so the campaign learned nothing about the change. A survivor is a decision
and is never tried again here.
"""
import json
import os
import sys

import annotate

UNDECIDED = "InfrastructureError"


def read(path):
    with open(path, encoding="utf-8-sig") as file:
        return json.load(file)


def write(path, value):
    with open(path, "w", encoding="utf-8") as file:
        json.dump(value, file, indent=1)


def pick(summary, output):
    left = [item for item in read(summary)["results"] if item["outcome"] == UNDECIDED]
    if left:
        annotate.show("notice", "Mutants to try again", [f"{item['sourceFile']}:{item['line']} {item['alteration']}, after {item['killingTest']}" for item in left])
        write(output, {"results": left})
    return 0 if left else 1


def merge(summary, second):
    first, again = read(summary), read(second)
    with open(os.path.join(os.path.dirname(second), "mutants.json"), encoding="utf-8-sig") as file:
        tried = {item["id"] for item in json.load(file)["mutants"]}
    if again["partial"]:
        return 1
    # A summary lists only what was not killed, so a tried mutant that is missing in the second one was killed.
    results = [item for item in first["results"] if item["outcome"] != UNDECIDED or item["mutantId"] not in tried]
    first["results"] = results + again["results"]
    first["triedAgain"] = sorted(tried)
    write(summary, first)
    return 0


if __name__ == "__main__":
    sys.exit({"pick": pick, "merge": merge}[sys.argv[1]](*sys.argv[2:]))
