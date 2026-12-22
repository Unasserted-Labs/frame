#!/usr/bin/env bash
# Run on a dedicated Xvfb display with a window manager and English GTK locale.
set -eu
samples/Minimal/bin/Release/net10.0/Minimal --smoke --picker &
app=$!
for i in {1..80}; do
 window=$(xdotool search --onlyvisible --name 'Select folder' | head -1)
 if [[ "$window" ]]; then xdotool windowactivate --sync "$window" key Escape; wait "$app"; exit $?; fi
 sleep .15
done
exit 1
