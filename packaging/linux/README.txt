Quick Sweep @VERSION@ for Linux (64-bit Intel and AMD, glibc 2.27 or newer)

Install:    ./install.sh        (as your normal user, never with sudo)
Update:     the same command from the newer download
Uninstall:  ~/.local/share/quicksweep/app/uninstall.sh

install.sh copies the program to ~/.local/share/quicksweep, adds it to your application menu and asks whether it should
start when you log in. It changes nothing outside your home folder. If a system library is missing it prints the command
that installs it and changes nothing.

On GNOME there is no tray icon until you add the extension "AppIndicator and KStatusNotifierItem Support"; until then
Quick Sweep is an ordinary window.

The README on the project page explains every page and what differs from the Windows version.
Quick Sweep is released under the MIT license (LICENSE). Bundled libraries: THIRD-PARTY-NOTICES.md.
