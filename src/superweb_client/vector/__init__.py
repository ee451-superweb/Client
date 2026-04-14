"""Client-local request-vector helpers."""

from .generator import (
    generate_default_request_vector_bytes,
    generate_default_request_vector_values,
    generate_request_vector_bytes,
    generate_request_vector_values,
)
from .spec import DEFAULT_VECTOR_LENGTH, DEFAULT_VECTOR_SEED, RequestVectorSpec, build_request_vector_spec

