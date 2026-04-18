# Python Backend

`backend/python/` contains the reusable Python implementation behind the
current CLI frontends.

Contents:

- `superweb_client/`: shared discovery, runtime protocol, session, and vector logic
- `tests/`: protocol and vector tests for the Python backend

The Termux frontend and the current Windows terminal frontend both import this
backend.

Current backend responsibilities also include:

- automatic `HEARTBEAT` acknowledgement while waiting for request results
- background `CLIENT_INFO_REQUEST` polling only while a request is still active,
  so terminal clients can notice when the main node disappears without polling
  forever after an idle `CLIENT_JOIN`
- artifact-backed large-result download handling under `Client/download/`
  where `cluster_artifact_id` is only the transfer/storage handle and
  `downloaded_to` is the actual local saved path
