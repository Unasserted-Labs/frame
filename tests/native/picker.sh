#!/usr/bin/env bash
# Run on a dedicated Xvfb display with a window manager and English GTK locale.
set -eu
profile=$(mktemp -d)
trap 'rm -rf "$profile"' EXIT
export XAUTHORITY="${XAUTHORITY:-$HOME/.Xauthority}" HOME="$profile"
export XDG_CONFIG_HOME="$HOME/.config" XDG_DATA_HOME="$HOME/.local/share" XDG_CACHE_HOME="$HOME/.cache"
samples/Minimal/bin/Release/net10.0/Minimal --smoke --picker &
app=$!
previous=
answer_dialog() {
  for i in {1..80}; do
    window=$(xdotool search --onlyvisible --name "^$1$" | head -1)
    if [[ "$window" && "$window" != "$previous" ]]; then
      previous=$window
      xdotool windowactivate --sync "$window" key "$2"
      return
    fi
    kill -0 "$app" || return 1
    sleep .15
  done
  echo "Timed out waiting for $1" >&2
  return 1
}
answer_dialog 'Select folder' Escape
answer_dialog 'Save As' Escape
answer_dialog 'Save As' Return
wait "$app"
