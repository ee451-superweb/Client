# HomeClusterClient

Minimal standalone client workspace for Home Cluster.

Current layout:

- `termux/`: runnable Python terminal client that discovers the home scheduler over mDNS, opens a TCP runtime session, and sends typed text as `CLIENT_REQUEST`
- `android/`: reserved for a future Android-native client
- `ios/`: reserved for a future iOS-native client

Quick start:

```bash
python termux/client.py
```

Optional direct-connect override:

```bash
python termux/client.py 192.168.1.148 --port 52020
```

The current scheduler behavior is intentionally minimal: each typed line is sent to `main_node` and the scheduler replies with an empty `CLIENT_RESPONSE`. The client keeps its own discovery and runtime protocol helpers under `Client/termux/` so it does not depend on the cluster-side implementation files.
