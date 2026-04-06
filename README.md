# HomeClusterClient

Minimal standalone client workspace for Home Cluster.

Current layout:

- `termux/`: runnable Python terminal client that can connect to the home scheduler and send typed text as `CLIENT_REQUEST`
- `android/`: reserved for a future Android-native client
- `ios/`: reserved for a future iOS-native client

Quick start:

```bash
python termux/client.py 192.168.1.148 --port 52020
```

The current scheduler behavior is intentionally minimal: each typed line is sent to `main_node` and the scheduler replies with an empty `CLIENT_RESPONSE`.