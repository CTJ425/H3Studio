#!/usr/bin/env bash
# Links this extension into a SwarmUI checkout: SwarmUI builds src/Extensions/H3Studio, and the code lives here.
# The folder and H3Studio.csproj must be real there (the build resolves "../../" from the real project folder);
# everything else is a symlink back to this repo. Rerun after adding a file.
set -euo pipefail
SWARM="${1:-$HOME/Project/SwarmUI}"
SRC="$(cd "$(dirname "$0")/H3Studio" && pwd)"
DST="$SWARM/src/Extensions/H3Studio"
[ -L "$DST" ] && rm "$DST"
mkdir -p "$DST"
cp "$SRC/H3Studio.csproj" "$DST/H3Studio.csproj"
for f in "$SRC"/*; do
  name="$(basename "$f")"
  [ "$name" = H3Studio.csproj ] && continue
  ln -sfn "$f" "$DST/$name"
done
# drop links to files that no longer exist here
find "$DST" -maxdepth 1 -xtype l -delete
echo "linked $(find "$DST" -maxdepth 1 -type l | wc -l) entries into $DST"
