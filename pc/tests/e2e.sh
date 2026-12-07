#!/usr/bin/env bash
# End-to-end test of the PC client against the fake phone (android/fakephone), headless.
# Covers: pairing with a code, a wrong code, paired reconnection with encryption, LAN discovery,
# USB-style token sessions without encryption, H.264 and H.265 video, Opus and PCM audio, input,
# clipboard and resize messages.
# Usage: pc/tests/e2e.sh [path/to/dexium]   (needs ffmpeg, java, and the built fakephone)
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
DEXIUM="${1:-$ROOT/pc/build/dexium}"
FAKE="$ROOT/android/fakephone/build/install/fakephone/bin/fakephone"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"; jobs -p | xargs -r kill 2>/dev/null || true' EXIT
export SDL_VIDEODRIVER=dummy SDL_AUDIODRIVER=dummy
PORT=27283

[ -x "$FAKE" ] || (cd "$ROOT/android" && ./gradlew -q :fakephone:installDist)

echo "== preparing media"
ffmpeg -loglevel error -f lavfi -i testsrc2=size=1920x1080:rate=60 -t 2 -c:v libx264 -preset ultrafast -tune zerolatency \
  -bf 0 -g 60 -pix_fmt yuv420p "$WORK/video.h264"
ffmpeg -loglevel error -f lavfi -i testsrc2=size=1280x720:rate=60 -t 2 -c:v libx265 -preset ultrafast -x265-params log-level=error:bframes=0:keyint=60 \
  -pix_fmt yuv420p "$WORK/video.h265"
ffmpeg -loglevel error -f lavfi -i sine=frequency=440:sample_rate=48000 -t 2 -ac 2 -c:a libopus -b:a 128k \
  -frame_duration 10 "$WORK/audio.opus"

pass=0
fail=0
check() {  # name, expected PC exit code, PC exit code
  if [ "$2" = "$3" ]; then echo "PASS: $1"; pass=$((pass+1)); else echo "FAIL: $1 (exit $3, expected $2)"; fail=$((fail+1)); fi
}

run_pc() {  # extra args...; leaves PC pid in $PC
  "$DEXIUM" --config-dir "$WORK/pc" --port $PORT --pairing-code 246810 "$@" >"$WORK/pc.log" 2>&1 &
  PC=$!
  for _ in $(seq 50); do grep -q "listening on port" "$WORK/pc.log" 2>/dev/null && return; sleep 0.1; done
}

echo "== 1. pairing with a wrong code is refused"
run_pc --test-frames 1 --test-timeout 8
set +e
"$FAKE" --port $PORT --mode pairing --code 111111 --pair-only --state "$WORK/phone.properties" 2>"$WORK/fake.log"
rc=$?
set -e
kill $PC 2>/dev/null; wait $PC 2>/dev/null || true
check "wrong pairing code refused" 11 $rc

echo "== 2. pairing with the right code"
run_pc --test-frames 1 --test-timeout 8
set +e
"$FAKE" --port $PORT --mode pairing --code 246810 --pair-only --state "$WORK/phone.properties" 2>"$WORK/fake.log"
rc=$?
set -e
kill $PC 2>/dev/null; wait $PC 2>/dev/null || true
check "pairing" 0 $rc
grep -q "Fake Galaxy" "$WORK/pc/dexium.conf" && check "PC stored the pairing" 0 0 || check "PC stored the pairing" 0 1

echo "== 3. paired, encrypted session found by discovery: H.264 + Opus"
run_pc --test-frames 60 --test-timeout 20
"$FAKE" --discover --host 127.0.0.1 --mode paired --state "$WORK/phone.properties" --video "$WORK/video.h264" \
  --opus "$WORK/audio.opus" --seconds 25 2>"$WORK/fake.log" &
FP=$!
set +e; wait $PC; rc=$?; set -e
kill $FP 2>/dev/null || true
grep -E "self-test|video:|audio:|connected" "$WORK/pc.log" || true
check "encrypted H.264 + Opus session" 0 $rc

echo "== 4. USB-style token session, unencrypted: H.265 + PCM"
TOKEN=00112233445566778899aabbccddeeff
run_pc --test-frames 60 --test-timeout 20 --accept-token $TOKEN --no-wireless
"$FAKE" --port $PORT --mode token --token $TOKEN --no-encrypt --video "$WORK/video.h265" --video-codec h265 \
  --size 1280x720 --seconds 25 2>"$WORK/fake.log" &
FP=$!
set +e; wait $PC; rc=$?; set -e
kill $FP 2>/dev/null || true
grep -E "self-test|video:|audio:|connected" "$WORK/pc.log" || true
check "token H.265 + PCM session" 0 $rc

echo "== 5. a wrong token is refused"
run_pc --test-frames 1 --test-timeout 6 --accept-token $TOKEN
set +e
"$FAKE" --port $PORT --mode token --token ffffffffffffffffffffffffffffffff 2>"$WORK/fake.log"
rc=$?
set -e
kill $PC 2>/dev/null; wait $PC 2>/dev/null || true
check "wrong token refused" 11 $rc

echo "== 6. an unpaired phone is told to pair"
run_pc --test-frames 1 --test-timeout 6
set +e
"$FAKE" --port $PORT --mode paired --state "$WORK/other-phone.properties" 2>"$WORK/fake.log"
rc=$?
set -e
kill $PC 2>/dev/null; wait $PC 2>/dev/null || true
grep -q "pair" "$WORK/fake.log" && check "unknown phone refused" 11 $rc || check "unknown phone refused (message)" 0 1

echo "== 7. USB mode drives adb: device check, app lookup, reverse tunnel, engine start with a fresh token"
cat >"$WORK/adb" <<FAKEADB
#!/usr/bin/env bash
# Stand-in for adb: answers what Dexium asks and "starts the engine" by running the fake phone.
echo "\$@" >>"$WORK/adb.log"
args=("\$@")
[ "\${args[0]}" = "-s" ] && args=("\${args[@]:2}")
case "\${args[0]}" in
  devices) printf 'List of devices attached\nFAKE123\tdevice\n' ;;
  reverse) exit 0 ;;
  shell)
    if [ "\${args[1]}" = "pm" ]; then echo "package:/data/app/com.dexium.app/base.apk"; exit 0; fi
    port= token=
    for ((i=0; i<\${#args[@]}; i++)); do
      [ "\${args[i]}" = "--port" ] && port=\${args[i+1]}
      [ "\${args[i]}" = "--token" ] && token=\${args[i+1]}
    done
    exec "$FAKE" --port "\$port" --mode token --token "\$token" --no-encrypt --video "$WORK/video.h264" --seconds 25
    ;;
esac
FAKEADB
chmod +x "$WORK/adb"
run_pc --test-frames 60 --test-timeout 25 --usb --adb "$WORK/adb" --no-wireless
set +e; wait $PC; rc=$?; set -e
grep -E "usb:|self-test" "$WORK/pc.log" || true
check "USB session through adb" 0 $rc
grep -q "reverse tcp:$PORT tcp:$PORT" "$WORK/adb.log" && check "adb reverse tunnel set up" 0 0 || check "adb reverse tunnel set up" 0 1
grep -q "CLASSPATH=/data/app/com.dexium.app/base.apk app_process / com.dexium.engine.Main --wired" "$WORK/adb.log" \
  && check "engine started from the app's APK" 0 0 || check "engine started from the app's APK" 0 1

echo
echo "$pass passed, $fail failed"
[ $fail -eq 0 ]
