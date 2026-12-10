#!/usr/bin/env bash
# Installs the Crystal console server to /opt/crystal and registers the systemd service.
# Usage (from the repository root, on the Linux server, as root):
#   ./Server.Console/deploy/install.sh /path/to/database   # folder holding Server.MirDB, Configs/, Envir/, Maps/
set -euo pipefail

DB_DIR="${1:?usage: install.sh <database-folder>}"
TARGET=/opt/crystal
REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"

command -v dotnet >/dev/null || { echo "dotnet 8 SDK not found; install it first."; exit 1; }
[ -f "$DB_DIR/Server.MirDB" ] || { echo "Server.MirDB not found in $DB_DIR"; exit 1; }

id crystal >/dev/null 2>&1 || useradd --system --home-dir "$TARGET" --shell /usr/sbin/nologin crystal
mkdir -p "$TARGET"

dotnet publish "$REPO_ROOT/Server.Console/Server.Console.csproj" -c Release -o "$TARGET"

# Copy the database without overwriting live account/guild data on re-install.
for item in Server.MirDB Configs Envir Maps; do
  if [ -e "$DB_DIR/$item" ] && [ ! -e "$TARGET/$item" ]; then
    cp -r "$DB_DIR/$item" "$TARGET/"
  fi
done

SETUP="$TARGET/Configs/Setup.ini"
if [ -f "$SETUP" ]; then
  sed -i 's/^IPAddress=127\.0\.0\.1/IPAddress=0.0.0.0/' "$SETUP"
  grep -q '^Language=' "$SETUP" || sed -i '0,/^\[General\]/s//[General]\nLanguage=Chinese/' "$SETUP"
fi

chown -R crystal:crystal "$TARGET"
install -m 644 "$REPO_ROOT/Server.Console/deploy/crystal-server.service" /etc/systemd/system/crystal-server.service
systemctl daemon-reload
systemctl enable crystal-server

echo "Installed. Set Admin:Token in $TARGET/appsettings.json, then: systemctl start crystal-server"
