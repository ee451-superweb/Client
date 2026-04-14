"""Deterministic client request-vector shape and metadata constants."""

from __future__ import annotations

from dataclasses import dataclass

DEFAULT_VECTOR_LENGTH = 32_768
DEFAULT_VECTOR_SEED = 0x0FEDCBA987654321
GENERATOR_ALGORITHM = "splitmix64_counter_to_float32_words_v1"


@dataclass(slots=True)
class RequestVectorSpec:
    """Shape information for one generated request vector."""

    length: int

    @property
    def vector_bytes(self) -> int:
        """Return the encoded size of the request vector."""

        return self.length * 4


def build_request_vector_spec(*, length: int | None = None) -> RequestVectorSpec:
    """Return the default or overridden request-vector shape."""

    resolved_length = DEFAULT_VECTOR_LENGTH if length is None else length
    if resolved_length <= 0:
        raise ValueError("length must be positive")
    return RequestVectorSpec(length=resolved_length)

