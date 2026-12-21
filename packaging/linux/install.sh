#!/usr/bin/env bash
# Installs Clutch Pad for the current user: no root, nothing outside your home folder.
#   bash install.sh             install or update, then start it
#   bash install.sh --uninstall remove it (your matches and settings stay in ~/.config/ClutchPad)
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
bin="$HOME/.local/bin"
apps="${XDG_DATA_HOME:-$HOME/.local/share}/applications"
icons="${XDG_DATA_HOME:-$HOME/.local/share}/icons/hicolor/256x256/apps"
autostart="${XDG_CONFIG_HOME:-$HOME/.config}/autostart/clutch-pad.desktop"

if [[ "${1:-}" == "--uninstall" ]]; then
  "$bin/clutch-pad" --quit 2>/dev/null || true
  rm -f "$bin/clutch-pad" "$apps/clutch-pad.desktop" "$icons/clutch-pad.png" "$autostart"
  echo "Clutch Pad is removed. Your matches and settings are still in ~/.config/ClutchPad; delete that folder to remove them too."
  echo "The game file is in CS2's cfg folder: gamestate_integration_clutchpad.cfg"
  exit 0
fi

if [[ "$(uname -m)" != "x86_64" ]]; then
  echo "Clutch Pad is built for 64-bit Intel and AMD computers (x86_64). This one is $(uname -m)." >&2
  exit 1
fi

"$bin/clutch-pad" --quit 2>/dev/null || true # an older version that is running
mkdir -p "$bin" "$apps" "$icons"
install -m 755 "$here/clutch-pad" "$bin/clutch-pad"
install -m 644 "$here/clutch-pad.png" "$icons/clutch-pad.png"
cat > "$apps/clutch-pad.desktop" <<DESKTOP
[Desktop Entry]
Type=Application
Name=Clutch Pad
GenericName=CS2 and Discord tablet panel
Comment=Live CS2 and Discord panel for your tablet
Exec="$bin/clutch-pad"
Icon=clutch-pad
Terminal=false
Categories=Game;Utility;
Keywords=cs2;counter-strike;discord;tablet;
DESKTOP
update-desktop-database "$apps" >/dev/null 2>&1 || true

# Point an existing autostart entry at the new place.
if [[ -f "$autostart" ]]; then
  sed -i "s|^Exec=.*|Exec=\"$bin/clutch-pad\" --tray|" "$autostart"
fi

echo "Clutch Pad is installed. Find it in your apps menu, or run: $bin/clutch-pad"
if command -v ufw >/dev/null 2>&1 && ufw status 2>/dev/null | grep -q "Status: active"; then
  echo
  echo "Your firewall (ufw) is on. So that your tablet can reach this computer, allow the port once:"
  echo "  sudo ufw allow 8388/tcp"
fi
if command -v firewall-cmd >/dev/null 2>&1 && firewall-cmd --state >/dev/null 2>&1; then
  echo
  echo "Your firewall (firewalld) is on. So that your tablet can reach this computer, allow the port once:"
  echo "  sudo firewall-cmd --permanent --add-port=8388/tcp && sudo firewall-cmd --reload"
fi
if ! command -v pactl >/dev/null 2>&1; then
  echo
  echo "For the volume sliders install pactl: pulseaudio-utils (Debian, Ubuntu, Fedora) or libpulse (Arch)."
fi

nohup "$bin/clutch-pad" >/dev/null 2>&1 &
echo "Starting. The setup page opens in your browser."
