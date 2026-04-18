# Windows Terminal Frontend

This folder contains the user-facing Windows terminal entrypoint for
`superweb-client`.

Use:

```bat
frontend\windows_terminal\start_superweb_client.cmd
```

That launcher:

- opens the interactive terminal menu
- requests elevation so it can add temporary Windows Firewall rules for mDNS
- bootstraps `Client/.venv` from `requirements.txt` on first run
- bootstraps the shared Python backend import path through `Client/client_bootstrap.py`
- removes those temporary rules when the session exits
- sends the default 32K vector when you choose option `1`
- prompts for `small`, `mid`, or `large` before sending `conv2d`
- accepts `--iteration-count` so you can ask the cluster to repeat one request
  multiple times before returning
- automatically saves returned vectors or matrices under `Client/download/`
- prints `cluster_artifact_id=...` only as the cluster-side storage handle, and
  shows the real local file path separately as `downloaded_to=...`
- starts client-info liveness polling only while a request is still active, so
  the terminal session can detect a dead main node without polling forever at idle

Today this frontend runs on top of the shared Python backend in
`backend/python/`.

The WinUI3 desktop frontend uses the native backend under
`backend/windows_native/`. If you want the chat-style desktop window instead of
the terminal menu, launch:

```bat
frontend\windows_winui3\start_superweb_client_winui3.cmd
```
