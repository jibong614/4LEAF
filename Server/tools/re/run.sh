#!/bin/sh
# 4LEAF 클라이언트 정적 분석 도구 실행기 (Git Bash / Linux)
#   Server/tools/re/run.sh 4Leaf.dll strs 4
#   Server/tools/re/run.sh 4Leaf.dll func 40031880
#   Server/tools/re/run.sh unpack-dice                    # Dice.dll UPX 해제 -> .cache/Dice_unpacked.dll
#   Server/tools/re/run.sh /work/Dice_unpacked.dll strs 4
# 환경 변수
#   DOCKER_CONTEXT   사용할 docker context (예: desktop-linux)
#   PATH_STYLE       wsl(기본: E:/x -> /mnt/e/x, WSL 안 Docker 엔진용) | native(Docker Desktop 등)
set -e
HERE=$(cd "$(dirname "$0")" && pwd)
ROOT=$(cd "$HERE/../../.." && pwd)
mkdir -p "$HERE/.cache"
daemon_path() {
  p=$(cd "$1" && (pwd -W 2>/dev/null || pwd))
  if [ "${PATH_STYLE:-wsl}" = "wsl" ]; then
    case "$p" in
      [A-Za-z]:/*) d=$(printf %s "$p" | cut -c1 | tr 'A-Z' 'a-z'); p="/mnt/$d${p#?:}";;
    esac
  fi
  printf %s "$p"
}
DOCKER="docker${DOCKER_CONTEXT:+ --context $DOCKER_CONTEXT}"
if ! $DOCKER image inspect 4leaf-re:local >/dev/null 2>&1; then
  $DOCKER build -q -t 4leaf-re:local "$HERE" >/dev/null
fi
GAME=$(daemon_path "$ROOT")
TOOLS=$(daemon_path "$HERE")
CACHE=$(daemon_path "$HERE/.cache")
if [ "$1" = "unpack-dice" ]; then
  MSYS_NO_PATHCONV=1 $DOCKER run --rm -v "$GAME":/game:ro -v "$CACHE":/work 4leaf-re:local \
    sh -c "cp /game/Dice.dll /work/Dice_unpacked.dll && upx -d /work/Dice_unpacked.dll"
  exit 0
fi
MSYS_NO_PATHCONV=1 exec $DOCKER run --rm -v "$GAME":/game:ro -v "$TOOLS":/tools:ro -v "$CACHE":/work \
  4leaf-re:local python /tools/an.py "$@"
