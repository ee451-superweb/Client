# superweb-client

Standalone client workspace for `superweb-cluster`.

The project is organized around a simple split:

- `assets/`: shared branding or static assets
- `backend/`: reusable implementation layers
- `frontend/`: user-facing launchers or future UI shells
- `client_bootstrap.py`: shared Python path bootstrap for script-style entrypoints

That keeps protocol logic and vector generation separate from the programs that
people actually launch.

## Layout

- `assets/branding/`: shared project icon assets used by the desktop frontend
- `client_bootstrap.py`: shared helper that puts `Client/` and `backend/python/` on `sys.path`
- `backend/python/superweb_client/`: shared Python backend used by current terminal frontends
- `backend/python/tests/`: Python backend protocol and vector tests
- `backend/windows_native/`: native Windows C++ backend used by the WinUI3 frontend
- `tests/windows_native_harness/`: lightweight console harness used by the Windows offline smoke tests
- `proto/`: client-local mirror of the current runtime proto, kept in sync with `backend/python/superweb_client/wire/proto/`
- `frontend/termux/`: Termux-oriented Python terminal frontends
- `frontend/windows_terminal/`: Windows terminal frontend and temporary firewall helper
- `frontend/windows_winui3/`: WinUI3 desktop frontend with a chat-style UI
- `frontend/android/`: placeholder for a future Android frontend
- `frontend/ios/`: placeholder for a future iOS frontend

At a glance:

```text
Client/
├── client_bootstrap.py
├── assets/
│   └── branding/
├── backend/
│   ├── python/
│   │   ├── superweb_client/
│   │   └── tests/
│   └── windows_native/
├── tests/
│   └── windows_native_harness/
├── download/
├── frontend/
│   ├── termux/
│   ├── windows_terminal/
│   ├── windows_winui3/
│   ├── android/
│   └── ios/
└── proto/
```

## Dependencies

This repo has two very different dependency profiles:

- running an existing frontend
- building frontends and native backends from source

### Runtime dependencies

- Termux frontend:
  - `python3` 3.10 or newer
  - a project-local `.venv`
  - Python packages from `requirements.txt`, including `numpy` and `protobuf`
- Windows terminal frontend:
  - Windows 10/11
  - `python` 3.10 or newer for the first-time `Client/.venv` bootstrap
  - administrator elevation if you want the temporary UDP 5353 firewall rules to be added automatically
- WinUI3 portable distribution under `frontend/windows_winui3/dist/`:
  - Windows 10 version 2004 or newer, x64
  - `.NET Desktop Runtime 8` x64 on the target machine
  - the published `app/` folder already carries the WinUI3 app binaries, branding assets, and the native backend DLL

### Build-from-source dependencies

- Python frontend/backend development:
  - `python` 3.10 or newer
  - `python setup.py` from the `Client/` root to create `.venv` and install `numpy`, `protobuf`, and the related Python tooling
- WinUI3 frontend development:
  - `.NET SDK 9.0.115`, pinned by [global.json](global.json)
  - Windows 10/11 x64
- Native Windows backend development:
  - Visual Studio Build Tools with the MSVC C++ toolchain
  - CMake

### Git tracking policy

- generated binaries under `backend/windows_native/build/`, `frontend/windows_winui3/bin/`, and `frontend/windows_winui3/dist/` are intentionally ignored
- source files such as [app.manifest](frontend/windows_winui3/app.manifest) remain tracked
- shared branding assets under [assets/branding](assets/branding) are tracked

## Current Request Model

The client currently supports two structured methods:

- `gemv`
- `conv2d`

For `gemv`, the client generates a deterministic
32K float32 request vector and sends it to the main node. The client does not
generate the 2 GiB matrix; that matrix stays on the compute side of the
cluster.

For `conv2d`, the client sends a typed request for the named `small`, `mid`,
or `large` workload, uploads the deterministic weight tensor over the TCP data
plane, and can either download the full result artifact or request a
`stats_only` summary. `object_id` / `stream_id` still flow through as normal
structured-request metadata.

Every structured request can also include an `iteration_count`, which tells
the cluster how many times to execute the same math before returning the final
output vector. When the main node accepts a session, it also assigns the client
its own runtime id such as `client-1`.

That does not mean "send the same CLIENT_REQUEST again and again." Instead, the
main node forwards one request through the cluster and compute backends repeat
the assigned math locally before returning one response.

The interactive launchers also support sending free UTF-8 content with method
`free_content` or another method name you enter manually. That is useful for
protocol debugging, even if the current main node may reject methods it does not
implement yet.

Returned vectors and matrices are saved automatically under:

```text
Client/download/
```

Small in-band responses are written there directly, and large artifact-backed
responses are fetched there through the data plane.

When the terminal frontends show `cluster_artifact_id=...`, that value is only
the cluster-side storage handle used for artifact transfer. The actual local
file saved on your machine is shown separately as `downloaded_to=...`.

The Python client session keeps a background liveness loop only while it still
has an active request in flight. During that window it sends
`CLIENT_INFO_REQUEST` every 5 seconds, treats each matching
`CLIENT_INFO_REPLY` as a successful refresh, and marks the cluster as dead only
after 10 consecutive missed replies. After the request finishes, the client
stops polling again.

## Python Environment

Prepare the client-local Python environment from the `Client/` directory:

```bash
python setup.py
```

That creates `Client/.venv` and installs the Python packages listed in
[requirements.txt](requirements.txt).

## Entrypoints

### Windows users

Launch:

```bat
frontend\windows_terminal\start_superweb_client.cmd
```

What it does:

- opens a terminal client menu
- prepares `Client/.venv` from `requirements.txt` if it does not exist yet
- temporarily adds Windows Firewall rules for UDP traffic involving mDNS port `5353`
- removes those temporary rules when the program exits
- lets you choose:
  - immediately generate a deterministic 32K vector and send `gemv`
  - send `conv2d` with `small`, `mid`, or `large` size
  - send free UTF-8 content
  - exit
- saves returned vectors or matrices into `Client/download/`

The Windows launcher currently uses the Python backend under
`backend/python/`. The native Windows backend is not the active terminal
runtime yet; it is used by the WinUI3 frontend instead.

The launcher requests administrator privileges because adding and removing
firewall rules requires elevation.

If you want a desktop UI instead of a terminal, launch:

```bat
frontend\windows_winui3\start_superweb_client_winui3.cmd
```

That WinUI3 frontend uses the native Windows backend and presents requests and
responses like a chat conversation, with both manual and automatic send modes.
It shows the assigned `client_id`, lets you choose the per-request
`iteration_count`, and keeps auto-send on a fixed one-second cadence so the
iteration setting only controls cluster-side compute repeats. The current
desktop flow now mirrors the Python Windows terminal client for `gemv`,
`conv2d`, and `free_content`, including `conv2d` full-result vs `stats_only`
mode selection, local download naming, automatic output saving under
`Client/download/`, and response timing / liveness details in the transcript.
It also tries to build the native backend DLL automatically if it is missing.
The shared project icon from `assets/branding/` is wired into the executable,
window icon, and WinUI3 sidebar branding.
If you want a published single-file desktop executable, run:

```bat
frontend\windows_winui3\publish_superweb_client_winui3.cmd
```

That publish step produces a single-file `.exe`, then copies the distributable
result to:

```text
frontend/windows_winui3/dist/
```

That `dist/` directory is the intended handoff artifact when you want to send
the desktop client to someone else. It contains:

- `start_superweb_client_winui3.cmd`: the recommended launcher
- `app/`: the published WinUI3 binaries
- `superweb-client-winui3-portable.zip`: a shareable archive of the same folder

I intentionally switched away from the previous "single huge EXE" approach,
because WinUI3 self-contained single-file publish inflated to well over 1 GB
and was not a practical distribution format.

### Termux users

Launch:

```bash
.venv/bin/python frontend/termux/terminal_client.py
```

It provides the same interactive menu:

- immediately generate a deterministic 32K vector and send `gemv`
- send `conv2d` with `small`, `mid`, or `large` size
- send free UTF-8 content
- exit

If you want a non-default request vector seed or default `object_id` / `stream_id`,
pass them on the command line:

```bash
.venv/bin/python frontend/termux/terminal_client.py --vector-seed 0x1234 --object-id matrix-A --stream-id run-1
```

## One-shot Python Tool

```bash
.venv/bin/python frontend/termux/client.py
```

Optional direct-connect override:

```bash
.venv/bin/python frontend/termux/client.py 192.168.1.148 --port 52020
```

Useful options:

- `--timeout 30`: set the TCP connect/socket polling timeout used by the Python client; this is no longer a per-request hard timeout
- `--vector-seed 0x1234`: change the deterministic 32K request vector
- `--save-output out.bin`: copy the auto-saved result from `Client/download/` to another path
- `--object-id` and `--stream-id`: populate structured request metadata

## Windows Native Backend

The native Windows backend lives in [backend/windows_native/](./backend/windows_native/README.md).
It exposes a stable C ABI so the active WinUI3 frontend can reuse the same
discovery, vector, and runtime protocol logic without embedding Python.

## Verification

Run the Python protocol tests from the `Client/` directory:

```bash
.venv/bin/python -m unittest backend.python.tests.test_protocol backend.python.tests.test_runtime_protocol backend.python.tests.test_vector_generator backend.python.tests.test_session
```

On Windows, you can also run the offline WinUI3-native smoke tests from the
`Client/` directory:

```powershell
.venv\Scripts\python.exe -m unittest discover -s backend\windows_native\tests -p "test_*.py"
```

Those smoke tests build and invoke `tests/windows_native_harness/`, which
reuses the same `NativeClientBackend.cs` service layer that the WinUI3 app uses
for `free_content`, `conv2d` stats mode, and `conv2d` full artifact download.
