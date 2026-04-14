"""Client-local tracing shim.

The client package keeps the same decorator shape as the cluster project so the
protocol helpers can stay structurally aligned without pulling in the server's
logging stack.
"""

from __future__ import annotations

from collections.abc import Callable
from typing import TypeVar

F = TypeVar("F", bound=Callable[..., object])


def trace_function(func: F) -> F:
    """Return the function unchanged."""

    return func

