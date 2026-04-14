# Windows Client Backend

`backends/windows/native/` contains the native C++ backend for `superweb-client`. It mirrors
the current `superweb-cluster` discovery and runtime protocol, generates the same
deterministic 32K request vector, and is designed to sit behind a future WinUI3
frontend.

If you only want to run the terminal client on Windows, use the launcher under
`backends/windows/` instead of calling this backend directly.

Current responsibilities:

- discover the main node over mDNS
- open and manage one TCP client session
- send `CLIENT_JOIN`
- send `CLIENT_REQUEST` for `fixed_matrix_vector_multiplication`
- decode `CLIENT_RESPONSE`
- expose a stable C ABI for higher-level Windows UI integrations

The Windows backend does not generate the 2 GiB benchmark matrix. That matrix is
owned by the cluster-side compute nodes. The client only generates the 32K
request vector that is sent with each fixed-matrix-vector request.

## Public ABI

The exported header is [superweb_client_backend.h](./include/superweb_client_backend.h).
The API is synchronous on purpose:

- UI code can keep threading decisions in the frontend layer
- the DLL remains simple to call from C++, C++/WinRT, or P/Invoke-style bridges

Important lifecycle notes:

- initialize `SwcResponse response{}` before first use
- call `swc_reset_response(&response)` before reusing a response buffer
- call `swc_free_vector(...)` for standalone generated vectors
- call `swc_close_client(...)` when the session is no longer needed

## Build

This backend builds as a DLL through CMake.

```powershell
cmake -S backends/windows/native -B backends/windows/native/build
cmake --build backends/windows/native/build --config Release
```

The produced library is intended to sit behind a higher-level Windows UI layer.
Future WinUI3 code can wrap these exports in an async service without having to
reimplement the mDNS or protobuf wire logic.
