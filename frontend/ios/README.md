# iOS Client

Planning for the iOS-native `superweb-client` frontend now lives in
[IOS_DEVELOPMENT_PLAN.md](IOS_DEVELOPMENT_PLAN.md).

The active simulator-first implementation now lives under:

- `SuperWebClientIOS.swiftpm/`: SwiftUI iOS app package that builds for the iOS Simulator
- `bridge/server.py`: local HTTP bridge that reuses the existing Python client backend
- `start_superweb_client_ios.sh`: helper that builds the app, boots the simulator, starts the Python bridge, installs the app, and launches it

The current implementation:

- reuse the mirrored runtime contract under `proto/`
- stay aligned with the request semantics in `backend/python/superweb_client/`
- present a three-screen WeChat-style flow:
  - scan and connect to the main node
  - choose a method like choosing a contact
  - enter a chat-style request screen with message history above and parameter controls below
- route simulator UI requests through the local Python bridge so discovery, connect, and send paths already hit the real shared backend

## Simulator Run

From the `Client/` root:

```bash
frontend/ios/start_superweb_client_ios.sh
```

What it does:

- prepares `Client/.venv`
- starts the local bridge on `http://127.0.0.1:8765`
- boots the `iPhone 17 Pro` simulator by default
- builds `SuperWebClientIOS.swiftpm`
- installs and launches `com.superweb.client.iossim`

The app currently expects the local bridge to be reachable at:

```text
http://127.0.0.1:8765
```

You can override the simulator device name with:

```bash
IOS_SIM_DEVICE="iPhone 17 Pro Max" frontend/ios/start_superweb_client_ios.sh
```
