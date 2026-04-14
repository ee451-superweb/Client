# Windows Terminal Launcher

This folder contains the user-facing Windows terminal entrypoint for
`superweb-client`.

Use:

```bat
backends\windows\start_superweb_client.cmd
```

That launcher:

- opens the interactive terminal menu
- requests elevation so it can add temporary Windows Firewall rules for mDNS
- removes those temporary rules when the session exits
- sends the default 32K vector immediately when you choose option `1`

The lower-level native backend used by future WinUI3 work lives under
`backends/windows/native/`.
