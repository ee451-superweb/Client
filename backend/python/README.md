# Python Backend

`backend/python/` contains the reusable Python implementation behind the
current CLI frontends.

Contents:

- `superweb_client/`: shared discovery, runtime protocol, session, and vector logic
- `tests/`: protocol and vector tests for the Python backend

The Termux frontend and the current Windows terminal frontend both import this
backend.
