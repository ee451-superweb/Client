#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
IOS_DIR="$ROOT_DIR/frontend/ios"
APP_DIR="$IOS_DIR/SuperWebClientIOS.swiftpm"
DERIVED_DATA_DIR="$IOS_DIR/build"
BRIDGE_PID_FILE="$IOS_DIR/.bridge.pid"
BRIDGE_LOG_FILE="$IOS_DIR/.bridge.log"
DEVICE_NAME="${IOS_SIM_DEVICE:-iPhone 17 Pro}"
BRIDGE_HOST="${IOS_BRIDGE_HOST:-127.0.0.1}"
BRIDGE_PORT="${IOS_BRIDGE_PORT:-8765}"
BUNDLE_ID="com.superweb.client.iossim"

cd "$ROOT_DIR"

python3 setup.py

if [[ -f "$BRIDGE_PID_FILE" ]]; then
    OLD_PID="$(cat "$BRIDGE_PID_FILE" 2>/dev/null || true)"
    if [[ -n "${OLD_PID:-}" ]] && kill -0 "$OLD_PID" 2>/dev/null; then
        echo "Stopping previous iOS bridge process $OLD_PID"
        kill "$OLD_PID" || true
        sleep 1
    fi
fi

echo "Starting Python bridge on http://$BRIDGE_HOST:$BRIDGE_PORT"
nohup "$ROOT_DIR/.venv/bin/python" "$IOS_DIR/bridge/server.py" --host "$BRIDGE_HOST" --port "$BRIDGE_PORT" >"$BRIDGE_LOG_FILE" 2>&1 &
BRIDGE_PID=$!
echo "$BRIDGE_PID" >"$BRIDGE_PID_FILE"

DEVICE_UDID="$(
    xcrun simctl list devices available \
        | awk -F'[()]' -v name="$DEVICE_NAME" '$1 ~ name { print $2; exit }'
)"

if [[ -z "$DEVICE_UDID" ]]; then
    echo "Unable to find available simulator named '$DEVICE_NAME'" >&2
    exit 1
fi

echo "Booting simulator $DEVICE_NAME ($DEVICE_UDID)"
xcrun simctl boot "$DEVICE_UDID" >/dev/null 2>&1 || true
open -a Simulator --args -CurrentDeviceUDID "$DEVICE_UDID" >/dev/null 2>&1 || true
xcrun simctl bootstatus "$DEVICE_UDID" -b

echo "Building SuperWebClientIOS"
(
    cd "$APP_DIR"
    xcodebuild \
        -scheme SuperWebClientIOS \
        -destination "platform=iOS Simulator,id=$DEVICE_UDID" \
        -derivedDataPath "$DERIVED_DATA_DIR" \
        build
)

APP_PATH="$(find "$DERIVED_DATA_DIR" -name 'SuperWebClientIOS.app' -print -quit)"
if [[ -z "$APP_PATH" ]]; then
    echo "Built app bundle not found under $DERIVED_DATA_DIR" >&2
    exit 1
fi

echo "Installing app: $APP_PATH"
xcrun simctl install "$DEVICE_UDID" "$APP_PATH"

echo "Launching app"
xcrun simctl launch "$DEVICE_UDID" "$BUNDLE_ID"

echo "Bridge pid: $BRIDGE_PID"
echo "Bridge log: $BRIDGE_LOG_FILE"
