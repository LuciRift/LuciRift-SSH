#!/usr/bin/env bash
#
# Builds the Linux package of LuciRift SSH: a .deb for Zorin OS 18, Ubuntu
# 24.04 and the distributions built on them.
#
# The app is published self-contained (it carries its own .NET runtime), so
# the package depends only on system libraries: WebKitGTK for the terminal,
# libsecret for the keyring, and what .NET itself needs (ICU, OpenSSL).
#
#   ./build-linux.sh                      # 0.1.0, for this machine's arch
#   ./build-linux.sh 1.2.0                # a version
#   ./build-linux.sh 1.2.0 linux-arm64    # another architecture
#
# The result is publish/linux/lucirift-ssh_<version>_<arch>.deb. Install it
# with:  sudo apt install ./publish/linux/lucirift-ssh_<version>_<arch>.deb
#
set -euo pipefail

version="${1:-0.1.0}"
default_rid="linux-x64"
[[ "$(uname -m)" == "aarch64" ]] && default_rid="linux-arm64"
rid="${2:-$default_rid}"

case "$rid" in
  linux-x64)   arch="amd64" ;;
  linux-arm64) arch="arm64" ;;
  *) echo "Unsupported runtime: $rid (use linux-x64 or linux-arm64)" >&2; exit 1 ;;
esac

root="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
project="$root/src/LuciRift.SSH.Linux/LuciRift.SSH.Linux.csproj"
publish="$root/publish/$rid"
out="$root/publish/linux"
stage="$out/stage-$arch"
package="lucirift-ssh"
install_dir="/opt/lucirift-ssh"

command -v dotnet >/dev/null || { echo "No .NET SDK found. Install it: sudo apt install dotnet-sdk-10.0" >&2; exit 1; }
command -v dpkg-deb >/dev/null || { echo "dpkg-deb is missing (it comes with dpkg)." >&2; exit 1; }

echo "==> Publishing $version for $rid, self-contained"
rm -rf "$publish"
dotnet publish "$project" \
  --configuration Release \
  --runtime "$rid" \
  --self-contained true \
  -p:Version="$version" \
  --output "$publish" \
  --nologo

# The things whose absence produces an app that installs and then does
# nothing, checked rather than assumed.
for needed in LuciRift.SSH Assets/Terminal/terminal.html Assets/Terminal/xterm.js Assets/Terminal/GeistMono.ttf; do
  [[ -e "$publish/$needed" ]] || { echo "The publish is missing $needed. A package built from it would not run." >&2; exit 1; }
done

echo "==> Staging the package"
rm -rf "$stage"
mkdir -p "$stage/DEBIAN" "$stage$install_dir" "$stage/usr/bin" \
         "$stage/usr/share/applications" "$stage/usr/share/doc/$package"
cp -a "$publish/." "$stage$install_dir/"
# Whatever the build machine's umask was: directories 755, files 644, and
# only the two programs executable.
find "$stage$install_dir" -type d -exec chmod 755 {} +
find "$stage$install_dir" -type f -exec chmod 644 {} +
chmod 755 "$stage$install_dir/LuciRift.SSH"
[[ -f "$stage$install_dir/createdump" ]] && chmod 755 "$stage$install_dir/createdump"
ln -s "$install_dir/LuciRift.SSH" "$stage/usr/bin/lucirift-ssh"

for size in 16 24 32 48 64 128 256 512; do
  icon="$root/branding/png/logo-$size.png"
  [[ -f "$icon" ]] || continue
  dir="$stage/usr/share/icons/hicolor/${size}x${size}/apps"
  mkdir -p "$dir"
  cp "$icon" "$dir/lucirift-ssh.png"
done

cat > "$stage/usr/share/applications/lucirift-ssh.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=LuciRift SSH
GenericName=SSH Client
Comment=Save your servers, connect in tabs, and move files over SFTP
Exec=lucirift-ssh
Icon=lucirift-ssh
Terminal=false
Categories=Network;RemoteAccess;System;TerminalEmulator;
Keywords=ssh;sftp;terminal;server;remote;
StartupWMClass=lucirift-ssh
StartupNotify=true
EOF

cp "$root/LICENSE" "$stage/usr/share/doc/$package/copyright"
cp "$root/THIRD-PARTY-NOTICES.md" "$stage/usr/share/doc/$package/THIRD-PARTY-NOTICES.md"

installed_kb="$(du -sk "$stage" | cut -f1)"
cat > "$stage/DEBIAN/control" <<EOF
Package: $package
Version: $version
Section: net
Priority: optional
Architecture: $arch
Maintainer: LuciRift <https://github.com/LuciRift/LuciRift-SSH>
Homepage: https://github.com/LuciRift/LuciRift-SSH
Installed-Size: $installed_kb
Depends: libc6, libgcc-s1, libstdc++6, zlib1g, libicu74 | libicu72 | libicu70, libssl3t64 | libssl3, ca-certificates, libfontconfig1, libx11-6, libice6, libsm6, libgtk-3-0t64 | libgtk-3-0, libwebkit2gtk-4.1-0, libsecret-1-0
Recommends: gnome-keyring
Description: Open-source SSH client with saved servers, tabs and SFTP
 LuciRift SSH saves your Linux servers, connects to them in tabs with a
 real xterm-256color terminal, copies and pastes the way you expect, and
 moves files over SFTP. Saved passwords are encrypted with a key kept in
 your login keyring. Backups made on Windows restore here, and the other
 way round.
EOF

# Refresh the menu and icon caches after install and removal.
cat > "$stage/DEBIAN/postinst" <<'EOF'
#!/bin/sh
set -e
if command -v update-desktop-database >/dev/null 2>&1; then update-desktop-database -q /usr/share/applications || true; fi
if command -v gtk-update-icon-cache >/dev/null 2>&1; then gtk-update-icon-cache -q -t -f /usr/share/icons/hicolor || true; fi
EOF
cp "$stage/DEBIAN/postinst" "$stage/DEBIAN/postrm"
chmod 755 "$stage/DEBIAN/postinst" "$stage/DEBIAN/postrm"

find "$stage" -path "$stage$install_dir" -prune -o -type d -exec chmod 755 {} +
find "$stage" -path "$stage$install_dir" -prune -o -type f ! -path "$stage/DEBIAN/post*" -exec chmod 644 {} +

deb="$out/${package}_${version}_${arch}.deb"
echo "==> Building $deb"
dpkg-deb --build --root-owner-group "$stage" "$deb" >/dev/null
rm -rf "$stage"

echo
echo "Package: $deb ($(du -h "$deb" | cut -f1))"
echo "Install: sudo apt install $deb"
