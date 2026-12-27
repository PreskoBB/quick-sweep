#!/bin/sh
# Removes Quick Sweep for the current user.
#   ./uninstall.sh                     asks before your settings are deleted (the default is to keep them)
#   ./uninstall.sh --keep-settings     asks nothing
#   ./uninstall.sh --delete-settings   asks nothing
set -eu

die() { printf '%s\n' "$*" >&2; exit 1; }

settings=ask
for arg in "$@"; do
  case $arg in
    --keep-settings) settings=keep ;;
    --delete-settings) settings=delete ;;
    *) die "Unknown option: $arg (known: --keep-settings, --delete-settings)" ;;
  esac
done

[ "$(id -u)" != 0 ] || die "Run uninstall.sh as your normal user, without sudo."
case ${HOME:-} in /*) ;; *) die "HOME is not set." ;; esac

data=${XDG_DATA_HOME:-}
case $data in "$HOME"/*) ;; *) data=$HOME/.local/share ;; esac
config=${XDG_CONFIG_HOME:-}
case $config in /*) ;; *) config=$HOME/.config ;; esac
state=${XDG_STATE_HOME:-}
case $state in /*) ;; *) state=$HOME/.local/state ;; esac
base=$data/quicksweep
dest=$base/app
link=$HOME/.local/bin/quicksweep

if [ "$settings" = ask ]; then
  settings=keep
  if [ -t 0 ]; then
    printf 'Also delete your Quick Sweep settings, history and added files? [y/N] '
    read -r answer || answer=
    case $answer in [Yy]*) settings=delete ;; esac
  fi
fi

# ends the program (no argument), or whatever runs from the given folder
end_processes() {
  pids=
  for process in /proc/[0-9]*; do
    exe=$(readlink "$process/exe" 2>/dev/null) || continue
    if [ -z "${1:-}" ]; then
      case $exe in */quicksweep | */quicksweep" (deleted)") pids="$pids ${process#/proc/}" ;; esac
    else
      case $exe in "$1"/*) pids="$pids ${process#/proc/}" ;; esac
    fi
  done
  [ -n "$pids" ] || return 0
  [ -n "${1:-}" ] || echo "Stopping the running Quick Sweep..."
  # shellcheck disable=SC2086
  kill $pids 2>/dev/null || true
  for pid in $pids; do
    waited=0
    while kill -0 "$pid" 2>/dev/null && [ "$waited" -lt 10 ]; do sleep 1; waited=$((waited + 1)); done
    kill -9 "$pid" 2>/dev/null || true
  done
}

end_processes

# a module may have changed things of its own; it gets the chance to put them back while its files are still there
for script in "$dest"/modules/*/uninstall.sh; do
  [ -f "$script" ] || continue
  sh "$script" || echo "Note: $script reported a problem."
done

# whatever a module still has running from the installed folder
installed=$(cd "$dest" 2>/dev/null && pwd -P) && end_processes "$installed/*" || true

made=$(cat "$dest/.created-dirs" 2>/dev/null || true)

rm -f "$config/autostart/quicksweep.desktop"
if [ -L "$link" ]; then
  case $(readlink "$link") in "$dest"/*) rm -f "$link" ;; esac
fi
rm -f "$data/applications/quicksweep.desktop" "$data"/icons/hicolor/*/apps/quicksweep.png
rm -rf "$dest" "$base/app.new" "$base/app.old"
case ${XDG_RUNTIME_DIR:-} in /*) rm -rf "$XDG_RUNTIME_DIR/quicksweep" ;; esac

if [ "$settings" = delete ]; then
  rm -rf "$state/quicksweep" "$config/quicksweep" "$base"
fi

if [ -f "$data/icons/hicolor/icon-theme.cache" ] && command -v gtk-update-icon-cache >/dev/null 2>&1; then
  gtk-update-icon-cache -f -t "$data/icons/hicolor" >/dev/null 2>&1 || true
fi
[ ! -d "$data/icons/hicolor" ] || touch "$data/icons/hicolor"

# the folders the installer made, deepest first, and only while they are empty
printf '%s\n' "$made" | sort -r | while IFS= read -r folder; do
  [ -n "$folder" ] && rmdir "$folder" 2>/dev/null || true
done

echo "Quick Sweep is removed."
if [ "$settings" = keep ]; then
  for folder in "$state/quicksweep" "$config/quicksweep" "$base"; do
    [ ! -d "$folder" ] || echo "Kept: $folder"
  done
fi
