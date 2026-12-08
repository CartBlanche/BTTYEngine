#!/bin/sh
# Plays BottleDemo's scripted scene twice in fresh processes and compares where everything ended up. Needs a display (it opens a window).
cd "$(dirname "$0")/../Demos/BottleDemo" || exit 1
dotnet build >/dev/null || exit 1
run() { dotnet run --no-build -- --scene --frames 1200 --hash | grep '^hash'; }
a=$(run); b=$(run)
echo "$a"; echo "$b"
[ -n "$a" ] && [ "$a" = "$b" ] && echo "SAME" || { echo "DIFFERENT"; exit 1; }
