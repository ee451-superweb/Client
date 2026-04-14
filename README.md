# superweb-client

Standalone client workspace for `superweb-cluster`.

The project is organized around one shared client core plus backend-specific
implementations. That keeps protocol logic, vector generation, and platform glue
separate while making it clearer that the Python backend and Windows backend play
the same role for different environments.

## Layout

- `src/superweb_client/`: shared Python client core
- `proto/`: client-local mirror of `superweb_cluster_runtime.proto`
- `backends/python/`: Python backend used by Termux and protocol tests
- `backends/windows/`: Windows backend entrypoints and helpers
- `backends/windows/native/`: native Windows C++ backend for future WinUI3 integration
- `platforms/android/`: placeholder for a future Android frontend
- `platforms/ios/`: placeholder for a future iOS frontend

## Current Request Model

The client currently supports one structured method:

- `fixed_matrix_vector_multiplication`

For that method, the client generates a deterministic 32K float32 request
vector and sends it to the main node. The client does not generate the 2 GiB
matrix; that matrix stays on the compute side of the cluster.

The interactive launchers also support sending free UTF-8 content with method
`free_content` or another method name you enter manually. That is useful for
protocol debugging, even if the current main node may reject methods it does not
implement yet.

## Entrypoints

### Windows users

Launch:

```bat
backends\windows\start_superweb_client.cmd
```

What it does:

- opens a terminal client menu
- temporarily adds Windows Firewall rules for UDP traffic involving mDNS port `5353`
- removes those temporary rules when the program exits
- lets you choose:
  - immediately generate a deterministic 32K vector and send `fixed_matrix_vector_multiplication`
  - send free UTF-8 content
  - exit

The Windows launcher requests administrator privileges because adding and
removing firewall rules requires elevation.

### Termux users

Launch:

```bash
python3 backends/python/terminal_client.py
```

It provides the same interactive menu:

- immediately generate a deterministic 32K vector and send `fixed_matrix_vector_multiplication`
- send free UTF-8 content
- exit

If you want a non-default request vector seed or default `object_id` / `stream_id`,
pass them on the command line:

```bash
python3 backends/python/terminal_client.py --vector-seed 0x1234 --object-id matrix-A --stream-id run-1
```

## One-shot Python Tool

```bash
python backends/python/client.py
```

Optional direct-connect override:

```bash
python backends/python/client.py 192.168.1.148 --port 52020
```

Useful options:

- `--vector-seed 0x1234`: change the deterministic 32K request vector
- `--save-output out.bin`: persist the returned float32 output vector bytes
- `--object-id` and `--stream-id`: populate structured request metadata

## Windows Native Backend

The native Windows backend lives in [backends/windows/native/](./backends/windows/native/README.md).
It exposes a stable C ABI so a future WinUI3 frontend can reuse the same
discovery, vector, and runtime protocol logic without embedding Python.

## Verification

Run the Python protocol tests from the `Client/` directory:

```bash
python -m unittest backends.python.test_protocol backends.python.test_runtime_protocol backends.python.test_vector_generator
```
