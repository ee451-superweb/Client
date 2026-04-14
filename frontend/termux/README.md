# Termux Frontend

`frontend/termux/` contains the user-facing Python launchers intended for
Termux-style environments.

Use:

```bash
python3 frontend/termux/terminal_client.py
```

For a one-shot request instead of the interactive menu:

```bash
python3 frontend/termux/client.py
```

Both launchers run on top of the shared Python backend in `backend/python/`.
Pass `--iteration-count <n>` if you want the cluster to execute the same
request math multiple times before returning.
