#pragma once

#include <winsock2.h>
#include <ws2tcpip.h>

#include <cstdint>
#include <string>
#include <vector>

#include "../include/superweb_client_backend.h"

namespace swc {

constexpr char kDefaultClientName[] = "windows superweb client";
constexpr char kMethodFixedMatrixVectorMultiplication[] = "fixed_matrix_vector_multiplication";
constexpr char kMethodFreeContent[] = "free_content";
constexpr char kDefaultMulticastGroup[] = "224.0.0.251";
constexpr char kMdnsServiceType[] = "_superweb-cluster._tcp.local.";
constexpr char kMdnsServiceRole[] = "main-node";
constexpr std::uint16_t kDefaultTcpPort = 52020;
constexpr std::uint16_t kDefaultDiscoveryPort = 5353;
constexpr std::uint32_t kDefaultVectorLength = 32768;
constexpr std::uint32_t kDefaultDiscoveryTimeoutMs = 3000;
constexpr std::uint32_t kDefaultDiscoveryAttempts = 3;
constexpr std::uint32_t kDefaultRetryDelayMs = 1000;
constexpr std::uint32_t kDefaultBufferSize = 2048;
constexpr std::uint8_t kDefaultMulticastTtl = 255;
constexpr std::uint32_t kMaxMessageSize = 4 * 1024 * 1024;
constexpr std::int32_t kStatusOk = 200;

struct ClientSession {
    SOCKET socket_handle = INVALID_SOCKET;
};

struct ClientResponseData {
    std::string client_id;
    std::string request_id;
    std::string method;
    std::string object_id;
    std::string stream_id;
    std::uint64_t timestamp_ms = 0;
    std::int32_t status_code = 0;
    std::string error_message;
    std::vector<float> output_values;
    std::uint32_t worker_count = 0;
    std::uint32_t client_count = 0;
    std::uint32_t iteration_count = 1;
};

struct MainNodeEndpoint {
    std::string host;
    std::uint16_t port = 0;
    std::string source;
};

bool ensure_winsock(char* error_message, std::uint32_t error_message_capacity);
void set_error(char* error_message, std::uint32_t error_message_capacity, const std::string& message);
std::uint64_t unix_time_ms();
std::string make_request_id();
std::string trim_utf8(const char* value, const char* fallback = "");
void clear_response(SwcResponse* response);
void fill_response(const ClientResponseData& decoded, SwcResponse* response);

bool generate_default_vector(
    std::uint64_t seed,
    std::vector<float>* output,
    char* error_message,
    std::uint32_t error_message_capacity);

bool discover_main_node(
    const std::string& client_name,
    const SwcDiscoveryOptions* options,
    MainNodeEndpoint* endpoint,
    char* error_message,
    std::uint32_t error_message_capacity);

bool open_client_socket(
    const std::string& host,
    std::uint16_t port,
    std::uint32_t timeout_ms,
    ClientSession* session,
    char* error_message,
    std::uint32_t error_message_capacity);

bool send_client_join(
    SOCKET socket_handle,
    const std::string& client_name,
    char* error_message,
    std::uint32_t error_message_capacity);

bool send_fixed_matrix_vector_request(
    SOCKET socket_handle,
    const std::string& client_name,
    const std::string& request_id,
    const std::string& object_id,
    const std::string& stream_id,
    std::uint64_t timestamp_ms,
    std::uint32_t iteration_count,
    const float* values,
    std::uint32_t value_count,
    char* error_message,
    std::uint32_t error_message_capacity);

bool send_free_content_request(
    SOCKET socket_handle,
    const std::string& client_name,
    const std::string& request_id,
    const std::string& method,
    const std::string& object_id,
    const std::string& stream_id,
    std::uint64_t timestamp_ms,
    std::uint32_t iteration_count,
    const std::string& content,
    char* error_message,
    std::uint32_t error_message_capacity);

bool receive_client_response(
    SOCKET socket_handle,
    ClientResponseData* response,
    char* error_message,
    std::uint32_t error_message_capacity);

}  // namespace swc
