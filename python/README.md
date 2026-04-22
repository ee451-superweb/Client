# Python End

`python/` contains the cross-platform Python implementation of `superweb-client`.
It is the reference end: the Windows-native and iOS ends mirror its behavior
through the shared `proto/` contract, but do not share code with it.

Contents:

- `superweb_client/`: discovery, runtime protocol, session, and vector logic
- `tests/`: protocol and vector tests
- `terminal/`: cross-platform interactive launcher (`interactive.py`), one-shot
  CLI (`oneshot.py`), Windows-only mDNS firewall guard (`firewall.py`), and the
  Windows convenience launcher (`start_windows.cmd`)
- `client_bootstrap.py`: sys.path helpers used by the launchers and tests
- `setup.py`: prepares `python/.venv` and installs `requirements.txt`

Runtime responsibilities also include:

- automatic `HEARTBEAT` acknowledgement while waiting for request results
- background `CLIENT_INFO_REQUEST` polling only while a request is still active,
  so the client can notice when the main node disappears without polling
  forever after an idle `CLIENT_JOIN`
- artifact-backed large-result download handling under `Client/python/download/`
  where `cluster_artifact_id` is only the transfer/storage handle and
  `downloaded_to` is the actual local saved path
- per-session rotating log files under `Client/python/logs/`, auto-created
  on first run
