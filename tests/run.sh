#!/bin/sh
# Requires mono-mcs, libmono-system-windows-forms4.0-cil, libgdiplus, fonts-dejavu-core, xvfb, xauth, nodejs and node-jsdom.
set -eu
cd "$(dirname "$0")/.."
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
export HOME="$tmp" XDG_CONFIG_HOME="$tmp/.config"
node tests/LiveStream.js
mcs -resource:app/LiveStream.js,LiveStream.js -langversion:5 -r:System.Windows.Forms -r:System.Drawing -main:IEViewer.MultiView \
    -out:"$tmp/test.exe" app/IEViewer.cs tests/MultiView.cs
xvfb-run -a mono "$tmp/test.exe"
