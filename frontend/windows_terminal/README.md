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
- removes those temporary rules when the session exits
- sends the default 32K vector immediately when you choose option `1`
- accepts `--iteration-count` so you can ask the cluster to repeat one request
  multiple times before returning

Today this frontend runs on top of the shared Python backend in
`backend/python/`.

The WinUI3 desktop frontend uses the native backend under
`backend/windows_native/`. If you want the chat-style desktop window instead of
the terminal menu, launch:

```bat
frontend\windows_winui3\start_superweb_client_winui3.cmd
```
