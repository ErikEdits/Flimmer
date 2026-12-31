"""Test tool for Flimmer Werkzeuge: asks a question, shows a progress bar, writes a file into the target folder."""
import os
import sys
import time

print("\x1b[36mFrage-Test\x1b[0m - Argumente:", sys.argv[1:])
print("Ordner:", os.getcwd(), "| FLIMMER_ZIEL:", os.environ.get("FLIMMER_ZIEL"))
name = input("Wie heisst die Datei? ")
for i in range(0, 101, 20):
    print(f"\r[{'#' * (i // 10):<10}] {i:3d} %", end="", flush=True)
    time.sleep(0.15)
print()
with open(os.path.join(os.environ["FLIMMER_ZIEL"], name + ".txt"), "w", encoding="utf-8") as f:
    f.write("geladen\n")
print("gespeichert:", name + ".txt")
