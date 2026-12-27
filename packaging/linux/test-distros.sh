#!/bin/bash
# Installs, runs and removes the Linux download on other distributions, in rootless podman containers, one image at a time.
#
#   packaging/linux/test-distros.sh <QuickSweep-linux-x64-*.tar.gz> [system ...]
#
# Without names, every system below. Results go to $RESULTS (default ./distro-results): <system>.log and two pictures per system.
# KEEP_IMAGES=1 keeps the images that were pulled. Nothing appears on any screen: the app draws into Xvfb inside the container.
set -u

package=$(readlink -f "${1:?usage: test-distros.sh <download.tar.gz> [system ...]}")
shift
[ -f "$package" ] || { echo "no such file: $package" >&2; exit 1; }
RESULTS=$(mkdir -p "${RESULTS:-distro-results}" && cd "${RESULTS:-distro-results}" && pwd)

declare -A image=(
  [fedora45]=registry.fedoraproject.org/fedora:45
  [ubuntu1804]=docker.io/library/ubuntu:18.04
  [ubuntu2204]=docker.io/library/ubuntu:22.04
  [ubuntu2604]=docker.io/library/ubuntu:26.04
  [debian12]=docker.io/library/debian:12
  [arch]=docker.io/library/archlinux:latest
  [tumbleweed]=registry.opensuse.org/opensuse/tumbleweed:latest
  [mint]=docker.io/linuxmintd/mint22-amd64:latest
  [alma8]=docker.io/library/almalinux:8
  [alpine]=docker.io/library/alpine:latest
)
all="fedora45 ubuntu1804 ubuntu2204 ubuntu2604 debian12 arch tumbleweed mint alma8 alpine"

# what the test needs to draw into and to talk over; none of it is needed by the program itself
harness() {
  case $1 in
    fedora45) echo "dnf install -y --setopt=install_weak_deps=False xorg-x11-server-Xvfb dbus-daemon" ;;
    alma8) echo "dnf install -y --setopt=install_weak_deps=False xorg-x11-server-Xvfb dbus-daemon dbus-x11" ;;
    ubuntu* | debian12 | mint) echo "apt-get update -qq && DEBIAN_FRONTEND=noninteractive apt-get install -y -qq --no-install-recommends xvfb dbus" ;;
    arch) echo "pacman -Sy --noconfirm --needed xorg-server-xvfb dbus" ;;
    tumbleweed) echo "zypper --non-interactive install --no-recommends xorg-x11-server-Xvfb dbus-1-daemon" ;;
  esac
}

# the command install.sh printed, made non-interactive
unattended() {
  case $1 in
    "sudo apt install "*) echo "apt-get update -qq && DEBIAN_FRONTEND=noninteractive apt-get install -y -qq ${1#sudo apt install }" ;;
    "sudo dnf install "*) echo "dnf install -y ${1#sudo dnf install }" ;;
    "sudo pacman -S --needed "*) echo "pacman -Sy --noconfirm --needed ${1#sudo pacman -S --needed }" ;;
    "sudo zypper install "*) echo "zypper --non-interactive install ${1#sudo zypper install }" ;;
    *) echo "false # do not know how to run: $1" ;;
  esac
}

# runs as the test user inside one session bus and one X display
session_script() {
  cat <<'EOF'
exec 2>&1
export HOME=/home/tester DISPLAY=:99
q=$HOME/.local/share/quicksweep/app/quicksweep
log=$HOME/.local/state/quicksweep/quicksweep.log
running() { for p in /proc/[0-9]*; do case $(readlink "$p/exe" 2>/dev/null) in */quicksweep | */quicksweep" (deleted)") echo "${p#/proc/}" ;; esac; done; }
echo "-- update with a display: it must start the program"
sh /tmp/dl/*/install.sh | tail -2
sleep 30
first=$(running)
if [ -n "$first" ]; then echo "PASS alive after 30 s (pid $first, window opened $(grep -c 'main window opened' "$log") time(s))"; else echo "FAIL not running after 30 s"; fi
echo "-- second start"
if timeout 20 "$q" --open=memory; then sleep 3; else echo "FAIL the second start exited with $?"; fi
if grep -q "main window opened (page memory)" "$log"; then echo "PASS the second start reached the first"; else echo "FAIL no memory page in the log"; fi
[ "$(running | wc -l)" = 1 ] && echo "PASS still one instance" || echo "FAIL instances: $(running | wc -l)"
echo "-- uninstall while it runs"
sh "$HOME/.local/share/quicksweep/app/uninstall.sh" --delete-settings
[ -z "$(running)" ] && echo "PASS stopped" || echo "FAIL still running"
EOF
}

run_one() {
  local name=$1 img=${image[$1]:-} box=qs-test-$1 had out=$RESULTS/$1
  [ -n "$img" ] || { echo "unknown system: $1"; return 1; }
  rm -rf "$out"; mkdir -p "$out"
  podman image exists "$img"; had=$?
  podman rm -f -t 0 "$box" >/dev/null 2>&1
  if ! podman run -d --name "$box" -v "$(dirname "$package")":/pkg:ro "$img" sleep 3600 >/dev/null; then echo "FAIL could not start $img"; return 1; fi

  root() { podman exec "$box" sh -c "$1"; }
  user() { podman exec -u tester -e HOME=/home/tester -w /home/tester "$box" sh -c "$1"; }
  # What the test user's home holds, without what the system writes for any graphical program, whether Quick Sweep is there or not:
  # the font library's cache, and the folders of the desktop's own services (accessibility, its settings store, the document
  # portal). Checked on Mint, where asking those services with no Quick Sweep anywhere creates the same folders.
  home_list() {
    user 'find /home/tester -mindepth 1 | sort' | grep -v -E '^/home/tester/(\.cache(/(fontconfig|at-spi|dconf|doc)(/.*)?)?|\.config(/glib-2\.0(/settings(/.*)?)?)?)$'
  }

  echo "== $name: $(root '. /etc/os-release; echo "$PRETTY_NAME"; getconf GNU_LIBC_VERSION 2>/dev/null || echo "no glibc"' | tr '\n' ' ')"
  root 'useradd -m -u 1234 tester 2>/dev/null || adduser -D -u 1234 tester' >/dev/null 2>&1
  root "mkdir -p /tmp/dl && tar -xzf /pkg/$(basename "$package") -C /tmp/dl && chmod -R a+rX /tmp/dl"

  if [ "$name" = alpine ]; then
    user 'sh /tmp/dl/*/install.sh --yes' ; echo "install.sh exit $? (2 or 1 with the musl sentence expected)"
  else
    home_list > "$out/home-before.txt"
    echo "-- install.sh on the bare image"
    bare=$(user 'sh /tmp/dl/*/install.sh --yes' 2>&1); code=$?
    printf '%s\n' "$bare" | head -8
    echo "exit $code"
    if [ "$code" = 2 ]; then
      command=$(printf '%s\n' "$bare" | grep -m1 '^  sudo ' | sed 's/^  //')
      echo "-- running what it printed: $command"
      root "$(unattended "$command")" >"$out/libs.log" 2>&1 || { echo "FAIL that command failed:"; tail -5 "$out/libs.log"; }
      bare=$(user 'sh /tmp/dl/*/install.sh --yes' 2>&1); code=$?
      printf '%s\n' "$bare" | head -3
      echo "exit $code"
    fi
    [ "$code" = 0 ] && echo "PASS installed" || echo "FAIL install.sh exit $code"
    echo "-- autostart entry: $(user 'grep ^Exec .config/autostart/quicksweep.desktop')"
    said=$(user '.local/bin/quicksweep --version' 2>&1)
    case $said in "Quick Sweep "[0-9]*) echo "PASS version: $said" ;; *) echo "FAIL version: $said" ;; esac
    user '.local/bin/quicksweep --dump=/tmp/dump.json' >"$out/dump.out" 2>&1; code=$?
    bytes=$(root 'wc -c < /tmp/dump.json 2>/dev/null || echo 0')
    [ "$code" = 0 ] && [ "$bytes" -gt 500 ] && echo "PASS dump: $bytes bytes" || { echo "FAIL dump: exit $code, $bytes bytes"; head -5 "$out/dump.out"; }
    user 'timeout 240 .local/bin/quicksweep --shots=/tmp/shots --demo' >"$out/shots.out" 2>&1; code=$?
    pictures=$(root 'ls /tmp/shots 2>/dev/null | wc -l')
    [ "$code" = 0 ] && [ "$pictures" -ge 10 ] && echo "PASS shots: $pictures pictures" || { echo "FAIL shots: exit $code, $pictures pictures"; head -8 "$out/shots.out"; }
    for picture in flyout memory; do podman cp "$box:/tmp/shots/$picture.png" "$out/$picture.png" 2>/dev/null; done

    echo "-- test harness (display and session bus)"
    root "$(harness "$name")" >"$out/harness.log" 2>&1 || { echo "FAIL harness:"; tail -5 "$out/harness.log"; }
    podman exec -d "$box" sh -c 'exec Xvfb :99 -screen 0 1280x800x24 -nolisten tcp -ac >/tmp/xvfb.log 2>&1' >/dev/null
    sleep 3
    session_script | podman exec -i "$box" sh -c 'cat > /tmp/session.sh'
    user 'if command -v dbus-run-session >/dev/null; then timeout 200 dbus-run-session -- sh /tmp/session.sh; else timeout 200 dbus-launch --exit-with-session sh /tmp/session.sh; fi' 2>&1 | grep -v -E '^dbus-daemon\[|SpiRegistry'
    echo "-- left in \$HOME after uninstall, compared with before the install:"
    home_list > "$out/home-after.txt"
    diff "$out/home-before.txt" "$out/home-after.txt" && echo "PASS nothing" || echo "FAIL something is left"
  fi

  podman rm -f -t 0 "$box" >/dev/null
  if [ "$had" != 0 ] && [ -z "${KEEP_IMAGES:-}" ]; then podman rmi "$img" >/dev/null; fi
}

systems=${*:-$all}
for system in $systems; do
  run_one "$system" 2>&1 | tee "$RESULTS/$system.log"
done
echo "== failures"
for system in $systems; do echo "$system: $(grep -c '^FAIL' "$RESULTS/$system.log")"; done
