#pragma once

#include <stdint.h>

#ifdef _WIN32
#if defined(SWC_BUILD_DLL)
#define SWC_API __declspec(dllexport)
#elif defined(SWC_USE_DLL)
#define SWC_API __declspec(dllimport)
#else
#define SWC_API
#endif
#define SWC_CALL __cdecl
#else
#define SWC_API
#define SWC_CALL
#endif

extern "C" {

/*
 * Stable C ABI for the Windows-native superweb client backend.
 *
 * The exported functions are synchronous by design so that a future WinUI3
 * frontend can choose its own threading model and wrap these calls behind
 * background tasks or coroutines.
 */

typedef void* SwcClientHandle;

typedef struct SwcDiscoveryOptions {
    const char* multicast_group;
    uint16_t udp_port;
    uint32_t discovery_timeout_ms;
    uint32_t discovery_attempts;
    uint32_t retry_delay_ms;
    uint32_t buffer_size;
    uint8_t multicast_ttl;
} SwcDiscoveryOptions;

typedef struct SwcEndpoint {
    char host[256];
    uint16_t port;
    char source[32];
} SwcEndpoint;

typedef struct SwcRequestOptions {
    const char* client_name;
    const char* request_id;
    const char* object_id;
    const char* stream_id;
    uint64_t timestamp_ms;
    uint32_t iteration_count;
} SwcRequestOptions;

typedef struct SwcVectorBuffer {
    float* values;
    uint32_t length;
} SwcVectorBuffer;

/*
 * Zero-initialize this struct before first use, for example:
 *   SwcResponse response{};
 * Call `swc_reset_response(&response)` before reusing it.
 */
typedef struct SwcResponse {
    int32_t status_code;
    uint64_t timestamp_ms;
    uint32_t output_length;
    uint32_t worker_count;
    uint32_t client_count;
    uint32_t iteration_count;
    char client_id[64];
    char request_id[128];
    char method[128];
    char object_id[128];
    char stream_id[128];
    char error_message[512];
    SwcVectorBuffer output_vector;
} SwcResponse;

SWC_API int SWC_CALL swc_generate_default_vector(
    uint64_t seed,
    SwcVectorBuffer* out_vector,
    char* error_message,
    uint32_t error_message_capacity);

SWC_API int SWC_CALL swc_discover_main_node(
    const char* client_name,
    const SwcDiscoveryOptions* options,
    SwcEndpoint* out_endpoint,
    char* error_message,
    uint32_t error_message_capacity);

SWC_API int SWC_CALL swc_open_client(
    const char* host,
    uint16_t port,
    uint32_t timeout_ms,
    SwcClientHandle* out_handle,
    char* error_message,
    uint32_t error_message_capacity);

SWC_API int SWC_CALL swc_join_client(
    SwcClientHandle handle,
    const char* client_name,
    SwcResponse* out_response,
    char* error_message,
    uint32_t error_message_capacity);

SWC_API int SWC_CALL swc_request_fixed_matrix_vector(
    SwcClientHandle handle,
    const SwcRequestOptions* options,
    const float* input_values,
    uint32_t value_count,
    SwcResponse* out_response,
    char* error_message,
    uint32_t error_message_capacity);

SWC_API int SWC_CALL swc_request_free_content(
    SwcClientHandle handle,
    const SwcRequestOptions* options,
    const char* method,
    const char* content,
    SwcResponse* out_response,
    char* error_message,
    uint32_t error_message_capacity);

SWC_API void SWC_CALL swc_reset_response(SwcResponse* response);
SWC_API void SWC_CALL swc_free_vector(SwcVectorBuffer* buffer);
SWC_API void SWC_CALL swc_close_client(SwcClientHandle handle);

}
