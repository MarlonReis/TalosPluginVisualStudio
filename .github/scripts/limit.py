"""Runs a program with a limit that nothing can hold back.

limit.py <minutes> <log> <program> [arguments...]

The output goes to a file and not to a pipe. A program that the tests opened can stay open after them, and it would keep a pipe open too, so the
step would never end. At the end this ends what the program left open, shows the log and returns the exit code of the program.
"""
import os
import subprocess
import sys


def end(process):
    """Ends the program, if it still runs, and the programs that it started."""
    if os.name == "nt":
        # Windows keeps the number of the parent after the parent ended.
        children = f"Get-CimInstance Win32_Process -Filter 'ParentProcessId={process.pid}' | ForEach-Object {{ taskkill /F /T /PID $_.ProcessId }}"
        subprocess.run(["powershell", "-NoProfile", "-Command", children], stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=60)
    if process.poll() is None:
        process.kill()
        process.wait(30)


def main(minutes, log, command):
    with open(log, "wb") as output:
        process = subprocess.Popen(command, stdin=subprocess.DEVNULL, stdout=output, stderr=subprocess.STDOUT)
        try:
            code = process.wait(float(minutes) * 60)
        except subprocess.TimeoutExpired:
            code = None
        end(process)
    with open(log, "a", encoding="utf-8") as output:
        output.write(f"\nNo end after {minutes} minutes.\n" if code is None else f"\nExit code {code} (0x{code & 0xFFFFFFFF:X}).\n")
    with open(log, encoding="utf-8", errors="replace") as output:
        sys.stdout.buffer.write(output.read().encode("utf-8"))
    return 1 if code is None or code != 0 else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1], sys.argv[2], sys.argv[3:]))
