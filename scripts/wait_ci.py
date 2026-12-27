#!/usr/bin/env python3
"""Wait for the CI run of exact commits, then print the failed tests and the totals.

    python scripts/wait_ci.py <sha> [<sha> ...] [--show REGEX] [--timeout MINUTES]

Name the commit that you pushed: a run proves only the commit it ran on, and HEAD may be ahead of it.
Exit code: 0 when every run succeeded, 1 when one did not, 2 when a run was not found or did not end in time.
Needs the GitHub CLI (gh), signed in, and a checkout of the repository as the current folder. Changes nothing.
"""
import argparse
import json
import re
import subprocess
import sys
import time

RESULT = re.compile(r"^\s*(Failed \S|Expected:|Actual:|Total tests:|(Passed|Failed|Skipped): +\d)|: error [A-Z]+\d+:")


def gh(*args):
    """The output of gh, or None when the call failed, for example because the network was away."""
    done = subprocess.run(["gh", *args], capture_output=True, text=True, encoding="utf-8", errors="replace")
    if done.returncode:
        print(f"gh: {done.stderr.strip()}", file=sys.stderr)
        return None
    return done.stdout


def wait(sha, deadline):
    """The newest run of this commit once it is over; None when time is up."""
    while True:
        runs = json.loads(gh("run", "list", "--commit", sha, "--limit", "1", "--json", "databaseId,status,conclusion,headBranch") or "[]")
        if runs and runs[0]["status"] == "completed":
            return runs[0]
        if time.monotonic() > deadline:
            print(f"{sha}: {'run ' + str(runs[0]['databaseId']) + ' is not over' if runs else 'no run found; is it pushed, with a pull request?'}")
            return None
        time.sleep(15 if runs else 5)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("sha", nargs="+")
    parser.add_argument("--show", type=re.compile, metavar="REGEX", help="also print the results of tests whose name matches")
    parser.add_argument("--timeout", type=float, default=20, metavar="MINUTES", help="for all runs together (default: 20)")
    args = parser.parse_args()
    if bad := [sha for sha in args.sha if not re.fullmatch("[0-9a-f]{40}", sha)]:
        parser.error(f"give the full 40 characters of the commit: {', '.join(bad)}")
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")

    deadline = time.monotonic() + args.timeout * 60
    code = 0
    for sha in args.sha:
        run = wait(sha, deadline)
        if run is None:
            code = 2
            continue
        print(f"{sha}: run {run['databaseId']} on {run['headBranch']}: {run['conclusion']}", flush=True)
        if run["conclusion"] != "success":
            code = max(code, 1)
        log = gh("run", "view", str(run["databaseId"]), "--log")
        if log is None:
            print("  the log could not be read")
        for line in (log or "").splitlines():
            text = re.sub(r"^.*?\d{4}-\d\d-\d\dT[\d:.]+Z ", "", line)
            if RESULT.search(text) or args.show and re.match(r"\s*(Passed|Skipped) \S", text) and args.show.search(text):
                print(f"  {text.strip()[:300]}")
    return code


if __name__ == "__main__":
    sys.exit(main())
