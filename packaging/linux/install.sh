#!/bin/sh
# Installs or updates Quick Sweep for the current user. Nothing outside your home folder is touched and nothing runs as root.
#   ./install.sh                  asks whether to start at login (an update keeps what you chose)
#   ./install.sh --yes            starts at login, asks nothing
#   ./install.sh --no-autostart   does not start at login, asks nothing
set -eu

die() { printf '%s\n' "$*" >&2; exit 1; }

login=ask
for arg in "$@"; do
  case $arg in
    --yes) [ "$login" = off ] || login=on ;;
    --no-autostart) login=off ;;
    *) die "Unknown option: $arg (known: --yes, --no-autostart)" ;;
  esac
done

[ "$(id -u)" != 0 ] || die "Run install.sh as your normal user, without sudo: Quick Sweep never runs as root."
case ${HOME:-} in /*) ;; *) die "HOME is not set, so there is no place to install into." ;; esac

arch=$(uname -m)
[ "$arch" = x86_64 ] || die "This download is for 64-bit Intel and AMD PCs (x86_64), and this one is $arch."

libc=$(getconf GNU_LIBC_VERSION 2>/dev/null || true)      # "glibc 2.39"
if [ -z "$libc" ]; then
  said=$(ldd --version 2>&1 || true)
  case $said in
    *musl*) die "This system uses the musl C library (Alpine and its relatives); Quick Sweep needs glibc." ;;
    *GLIBC* | *"GNU libc"*) libc=$(printf '%s\n' "$said" | head -n 1) ;;     # "ldd (GNU libc) 2.39"
    *) die "No glibc was found. Quick Sweep needs glibc 2.27 or newer." ;;
  esac
fi
version=${libc##* }
major=${version%%.*}
minor=${version#*.}
minor=${minor%%.*}
if [ "$major" -lt 2 ] || { [ "$major" -eq 2 ] && [ "$minor" -lt 27 ]; }; then
  die "This system has glibc $version; Quick Sweep needs 2.27 or newer."
fi

here=$(CDPATH='' cd -- "$(dirname -- "$0")" && pwd)
[ -f "$here/app/quicksweep" ] || die "There is no app folder next to install.sh. Extract the whole download first."

# ---- the system libraries the program loads ---------------------------------------------------------------------------
ldconfig_list=
for tool in ldconfig /sbin/ldconfig /usr/sbin/ldconfig; do
  if command -v "$tool" >/dev/null 2>&1; then ldconfig_list=$("$tool" -p 2>/dev/null || true); break; fi
done

have_lib() {
  if [ -n "$ldconfig_list" ]; then
    printf '%s\n' "$ldconfig_list" | grep -q "^[[:space:]]*$1 (libc6,x86-64"
  else
    [ -e "/usr/lib64/$1" ] || [ -e "/usr/lib/x86_64-linux-gnu/$1" ] || [ -e "/lib/x86_64-linux-gnu/$1" ] || [ -e "/lib64/$1" ] || [ -e "/usr/lib/$1" ]
  fi
}

# package of a library: apt dnf pacman zypper xbps emerge apk
packages() {
  case $1 in
    libX11.so.6)       echo "libx11-6 libX11 libx11 libX11-6 libX11 x11-libs/libX11 libx11" ;;
    libICE.so.6)       echo "libice6 libICE libice libICE6 libICE x11-libs/libICE libice" ;;
    libSM.so.6)        echo "libsm6 libSM libsm libSM6 libSM x11-libs/libSM libsm" ;;
    libXrandr.so.2)    echo "libxrandr2 libXrandr libxrandr libXrandr2 libXrandr x11-libs/libXrandr libxrandr" ;;
    libXi.so.6)        echo "libxi6 libXi libxi libXi6 libXi x11-libs/libXi libxi" ;;
    libXcursor.so.1)   echo "libxcursor1 libXcursor libxcursor libXcursor1 libXcursor x11-libs/libXcursor libxcursor" ;;
    libfontconfig.so.1) echo "libfontconfig1 fontconfig fontconfig libfontconfig1 fontconfig media-libs/fontconfig fontconfig-libs" ;;
    libstdc++.so.6)    echo "libstdc++6 libstdc++ gcc-libs libstdc++6 libstdc++ sys-devel/gcc libstdc++" ;;
  esac
}

missing=
for lib in libX11.so.6 libICE.so.6 libSM.so.6 libXrandr.so.2 libXi.so.6 libXcursor.so.1 libfontconfig.so.1 libstdc++.so.6; do
  have_lib "$lib" || missing="$missing $lib"
done

if [ -n "$missing" ]; then
  column='' command=''
  for manager in apt-get:1 dnf:2 pacman:3 zypper:4 xbps-install:5 emerge:6 apk:7; do
    if command -v "${manager%:*}" >/dev/null 2>&1; then column=${manager#*:}; break; fi
  done
  case $column in
    1) command="sudo apt install" ;;
    2) command="sudo dnf install" ;;
    3) command="sudo pacman -S --needed" ;;
    4) command="sudo zypper install" ;;
    5) command="sudo xbps-install -S" ;;
    6) command="sudo emerge --ask" ;;
    7) command="sudo apk add" ;;
  esac
  printf 'Quick Sweep needs these system libraries and they are missing:%s\n' "$missing" >&2
  if [ -n "$column" ]; then
    wanted=
    for lib in $missing; do wanted="$wanted $(packages "$lib" | cut -d' ' -f"$column")"; done
    printf 'Install them with:\n  %s%s\n' "$command" "$wanted" >&2
  else
    printf 'Install them with your package manager.\n' >&2
  fi
  printf 'Then run install.sh again. Nothing was changed.\n' >&2
  exit 2
fi

# ---- where everything goes --------------------------------------------------------------------------------------------
data=${XDG_DATA_HOME:-}
case $data in "$HOME"/*) ;; *) data=$HOME/.local/share ;; esac
config=${XDG_CONFIG_HOME:-}
case $config in /*) ;; *) config=$HOME/.config ;; esac
state=${XDG_STATE_HOME:-}
case $state in /*) ;; *) state=$HOME/.local/state ;; esac
base=$data/quicksweep
dest=$base/app
new=$base/app.new
old=$base/app.old
entry=$config/autostart/quicksweep.desktop

update=no
if [ -d "$dest" ] || [ -d "$old" ]; then update=yes; fi

if [ "$login" = ask ]; then
  if [ "$update" = yes ]; then
    login=keep
  elif [ -t 0 ]; then
    printf 'Start Quick Sweep when you log in? [Y/n] '
    read -r answer || answer=
    case $answer in [Nn]*) login=off ;; *) login=on ;; esac
  else
    login=on
  fi
fi

# folders that did not exist are remembered, so that uninstall.sh can take exactly those away again
made=
mk() {
  [ -d "$1" ] && return 0
  mk "$(dirname -- "$1")"
  mkdir "$1"
  made="$made$1
"
}

# ---- build the new copy beside the old one, then swap ------------------------------------------------------------------
cleanup() {
  rm -rf "$new"
  if [ ! -d "$dest" ] && [ -d "$old" ]; then mv "$old" "$dest"; fi
}
trap cleanup EXIT
trap 'exit 130' INT TERM HUP

mk "$base"
cleanup                                   # an earlier run that was interrupted half-way
rm -rf "$old"
echo "Copying the program. This can take a minute..."
cp -Rp "$here/app" "$new"
chmod 755 "$new/quicksweep"
cp "$here/uninstall.sh" "$new/uninstall.sh"
chmod 755 "$new/uninstall.sh"
[ ! -f "$dest/.created-dirs" ] || cp "$dest/.created-dirs" "$new/.created-dirs"

# modules that are installed and not part of this download stay
if [ -d "$dest/modules" ]; then
  mkdir -p "$new/modules"
  for item in "$dest/modules"/* "$dest/modules"/.[!.]*; do
    [ -e "$item" ] || [ -L "$item" ] || continue
    [ -e "$new/modules/${item##*/}" ] || cp -Rp "$item" "$new/modules/"
  done
fi

# stop a running copy of this user, and a module's helpers that run from the installed folder. (Which program another user's
# process runs cannot be read, so only our own are found.)
installed=$(cd "$dest" 2>/dev/null && pwd -P) || installed=$dest
pids=
for process in /proc/[0-9]*; do
  exe=$(readlink "$process/exe" 2>/dev/null) || continue
  case $exe in */quicksweep | */quicksweep" (deleted)" | "$installed"/*) pids="$pids ${process#/proc/}" ;; esac
done
if [ -n "$pids" ]; then
  echo "Stopping the running Quick Sweep..."
  # shellcheck disable=SC2086
  kill $pids 2>/dev/null || true
  for pid in $pids; do
    waited=0
    while kill -0 "$pid" 2>/dev/null && [ "$waited" -lt 10 ]; do sleep 1; waited=$((waited + 1)); done
    kill -9 "$pid" 2>/dev/null || true
  done
fi

[ ! -d "$dest" ] || mv "$dest" "$old"
mv "$new" "$dest"
rm -rf "$old"
trap - EXIT

# ---- the command, the menu entry, the icons ----------------------------------------------------------------------------
mk "$HOME/.local/bin"
link=$HOME/.local/bin/quicksweep
if [ -L "$link" ] || [ ! -e "$link" ]; then
  rm -f "$link"
  ln -s "$dest/quicksweep" "$link"
else
  echo "Note: $link exists and is not ours, so it was left as it is."
fi

mk "$data/applications"
# the path as a quoted Exec argument, by the desktop entry rules
exec_path=$(printf '%s' "$dest/quicksweep" | sed 's/[\\"`$]/\\&/g; s/\\/\\\\/g; s/%/%%/g')
cat > "$data/applications/quicksweep.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=Quick Sweep
GenericName=System monitor
Comment=Temperatures, memory and disk at a glance
Exec="$exec_path"
Icon=quicksweep
Terminal=false
Categories=System;Monitor;
StartupWMClass=quicksweep
EOF

for folder in "$dest"/icons/hicolor/*/apps; do
  [ -f "$folder/quicksweep.png" ] || continue
  size=${folder%/apps}
  size=${size##*/}
  mk "$data/icons/hicolor/$size/apps"
  cp "$folder/quicksweep.png" "$data/icons/hicolor/$size/apps/quicksweep.png"
done
# Only a cache that is there already is refreshed: a new one in your folder would hide icons that other programs add later
if [ -f "$data/icons/hicolor/icon-theme.cache" ] && command -v gtk-update-icon-cache >/dev/null 2>&1; then
  gtk-update-icon-cache -f -t "$data/icons/hicolor" >/dev/null 2>&1 || true
fi
[ ! -d "$data/icons/hicolor" ] || touch "$data/icons/hicolor"

# ---- start at login: the app writes the file, the same one its own switch reads ----------------------------------------
case $login in
  on)
    mk "$config/autostart"
    mk "$state"
    "$dest/quicksweep" --autostart=on || echo "Could not set start at login; the switch is in Settings."
    ;;
  off)
    if [ -e "$entry" ]; then "$dest/quicksweep" --autostart=off || echo "Could not turn start at login off; the switch is in Settings."; fi
    ;;
esac

printf '%s' "$made" >> "$dest/.created-dirs"

if [ "$update" = yes ]; then echo "Quick Sweep is updated."; else echo "Quick Sweep is installed."; fi
echo "Start it from your application menu, or with: ~/.local/bin/quicksweep"
echo "To remove it: ~/.local/share/quicksweep/app/uninstall.sh"
if [ -n "${DISPLAY:-}" ]; then
  # A file manager's "Run in Terminal" closes the window as soon as this script ends; the program must live on.
  trap '' HUP
  if command -v setsid >/dev/null 2>&1; then
    setsid "$dest/quicksweep" </dev/null >/dev/null 2>&1 &
  else
    nohup "$dest/quicksweep" </dev/null >/dev/null 2>&1 &
  fi
  echo "Starting it now."
elif [ -n "${WAYLAND_DISPLAY:-}" ]; then
  echo "This session has no XWayland (DISPLAY is empty), and Quick Sweep needs it for its window."
fi
