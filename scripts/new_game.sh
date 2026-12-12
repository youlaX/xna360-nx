#!/bin/sh
# Starts a new game from games/_template.
#
#   scripts/new_game.sh <folder> <id> <titleId> [<contentType>]
#
# for example: scripts/new_game.sh mygame mygame-nx 584109AB
# Then fill in games/<folder>/game.json (name, assembly) and follow docs/porting.md.
set -eu
[ $# -ge 3 ] || { sed -n '2,7p' "$0"; exit 2; }
R=$(cd "$(dirname "$0")/.." && pwd)
D="$R/games/$1"
[ ! -e "$D" ] || { echo "$D exists"; exit 1; }
cp -r "$R/games/_template" "$D"
rm "$D/README.md"
python3 -I - "$D/game.json" "$2" "$3" "${4:-000D0000}" <<'EOF'
import json, sys
p, gid, title, ctype = sys.argv[1:5]
int(title, 16); int(ctype, 16)
g = json.load(open(p))
g.update(id=gid, titleId=title.upper(), contentType=ctype.upper())
open(p, 'w').write(json.dumps(g, indent=2) + '\n')
EOF
mkdir -p "$D/docs"
echo "games/$1: fill in name and assembly in game.json, then: scripts/prepare.sh games/$1 <package> <work_dir> <renut_nx_ultimate_base>"
