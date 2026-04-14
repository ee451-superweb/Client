#include "backend_internal.h"

#include <algorithm>
#include <chrono>
#include <cstdlib>
#include <cstring>
#include <memory>
#include <sstream>

namespace swc {

namespace {

bool g_winsock_ready = false;

void copy_text(char* destination, std::size_t capacity, const std::string& value) {
    if (destination == nullptr || capacity == 0U) {
        return;
    }
    const std::size_t copy_length = std::min<std::size_t>(capacity - 1U, value.size());
    std::memcpy(destination, value.data(), copy_length);
    destination[copy_length] = '\0';
}

}  // namespace

bool ensure_winsock(char* error_message, std::uint32_t error_message_capacity) {
    if (g_winsock_ready) {
        return true;
    }

    WSADATA winsock_data{};
    const int status = WSAStartup(MAKEWORD(2, 2), &winsock_data);
    if (status != 0) {
        set_error(error_message, error_message_capacity, "WSAStartup failed while initializing the Windows client backend");
        return false;
    }

    g_winsock_ready = true;
    return true;
}

void set_error(char* error_message, std::uint32_t error_message_capacity, const std::string& message) {
    if (error_message == nullptr || error_message_capacity == 0U) {
        return;
    }
    copy_text(error_message, error_message_capacity, message);
}

std::uint64_t unix_time_ms() {
    const auto now = std::chrono::time_point_cast<std::chrono::milliseconds>(std::chrono::system_clock::now());
    return static_cast<std::uint64_t>(now.time_since_epoch().count());
}

std::string make_request_id() {
    std::ostringstream builder;
    builder << "windows-client-" << unix_time_ms();
    return builder.str();
}

std::string trim_utf8(const char* value, const char* fallback) {
    std::string text = value != nullptr ? value : (fallback != nullptr ? fallback : "");
    const std::size_t first = text.find_first_not_of(" \t\r\n");
    if (first == std::string::npos) {
        return fallback != nullptr ? fallback : "";
    }
    const std::size_t last = text.find_last_not_of(" \t\r\n");
    return text.substr(first, last - first + 1U);
}

void clear_response(SwcResponse* response) {
    if (response == nullptr) {
        return;
    }
    std::memset(response, 0, sizeof(*response));
}

void fill_response(const ClientResponseData& decoded, SwcResponse* response) {
    if (response == nullptr) {
        return;
    }

    // The public ABI keeps response fields in POD buffers so WinUI3 can consume
    // them without depending on C++ STL types.
    clear_response(response);
    response->status_code = decoded.status_code;
    response->timestamp_ms = decoded.timestamp_ms;
    response->output_length = static_cast<std::uint32_t>(decoded.output_values.size());
    response->worker_count = decoded.worker_count;
    response->client_count = decoded.client_count;
    response->iteration_count = decoded.iteration_count;

    copy_text(response->client_id, sizeof(response->client_id), decoded.client_id);
    copy_text(response->request_id, sizeof(response->request_id), decoded.request_id);
    copy_text(response->method, sizeof(response->method), decoded.method);
    copy_text(response->object_id, sizeof(response->object_id), decoded.object_id);
    copy_text(response->stream_id, sizeof(response->stream_id), decoded.stream_id);
    copy_text(response->error_message, sizeof(response->error_message), decoded.error_message);

    if (!decoded.output_values.empty()) {
        const std::size_t byte_count = decoded.output_values.size() * sizeof(float);
        response->output_vector.values = static_cast<float*>(std::malloc(byte_count));
        if (response->output_vector.values != nullptr) {
            std::memcpy(response->output_vector.values, decoded.output_values.data(), byte_count);
            response->output_vector.length = static_cast<std::uint32_t>(decoded.output_values.size());
        } else {
            response->output_length = 0;
            response->output_vector.length = 0;
            copy_text(response->error_message, sizeof(response->error_message), "unable to allocate the response output buffer");
        }
    }
}

bool open_client_socket(
    const std::string& host,
    std::uint16_t port,
    std::uint32_t timeout_ms,
    ClientSession* session,
    char* error_message,
    std::uint32_t error_message_capacity) {
    if (session == nullptr) {
        set_error(error_message, error_message_capacity, "session output is null");
        return false;
    }
    if (!ensure_winsock(error_message, error_message_capacity)) {
        return false;
    }

    addrinfo hints{};
    hints.ai_family = AF_INET;
    hints.ai_socktype = SOCK_STREAM;
    hints.ai_protocol = IPPROTO_TCP;

    addrinfo* results = nullptr;
    const std::string port_text = std::to_string(port);
    if (getaddrinfo(host.c_str(), port_text.c_str(), &hints, &results) != 0) {
        set_error(error_message, error_message_capacity, "unable to resolve the main-node TCP endpoint");
        return false;
    }

    std::unique_ptr<addrinfo, decltype(&freeaddrinfo)> result_guard(results, freeaddrinfo);
    for (addrinfo* current = results; current != nullptr; current = current->ai_next) {
        SOCKET socket_handle = socket(current->ai_family, current->ai_socktype, current->ai_protocol);
        if (socket_handle == INVALID_SOCKET) {
            continue;
        }

        const DWORD socket_timeout = timeout_ms;
        setsockopt(socket_handle, SOL_SOCKET, SO_RCVTIMEO, reinterpret_cast<const char*>(&socket_timeout), sizeof(socket_timeout));
        setsockopt(socket_handle, SOL_SOCKET, SO_SNDTIMEO, reinterpret_cast<const char*>(&socket_timeout), sizeof(socket_timeout));

        if (connect(socket_handle, current->ai_addr, static_cast<int>(current->ai_addrlen)) == 0) {
            session->socket_handle = socket_handle;
            return true;
        }

        closesocket(socket_handle);
    }

    set_error(error_message, error_message_capacity, "unable to connect to the main-node TCP endpoint");
    return false;
}

}  // namespace swc

extern "C" {

int SWC_CALL swc_generate_default_vector(
    std::uint64_t seed,
    SwcVectorBuffer* out_vector,
    char* error_message,
    std::uint32_t error_message_capacity) {
    if (out_vector == nullptr) {
        swc::set_error(error_message, error_message_capacity, "out_vector is null");
        return 0;
    }

    out_vector->values = nullptr;
    out_vector->length = 0;

    std::vector<float> values;
    if (!swc::generate_default_vector(seed, &values, error_message, error_message_capacity)) {
        return 0;
    }

    const std::size_t byte_count = values.size() * sizeof(float);
    out_vector->values = static_cast<float*>(std::malloc(byte_count));
    if (out_vector->values == nullptr) {
        swc::set_error(error_message, error_message_capacity, "unable to allocate the request vector buffer");
        return 0;
    }

    std::memcpy(out_vector->values, values.data(), byte_count);
    out_vector->length = static_cast<std::uint32_t>(values.size());
    return 1;
}

int SWC_CALL swc_discover_main_node(
    const char* client_name,
    const SwcDiscoveryOptions* options,
    SwcEndpoint* out_endpoint,
    char* error_message,
    std::uint32_t error_message_capacity) {
    if (out_endpoint == nullptr) {
        swc::set_error(error_message, error_message_capacity, "out_endpoint is null");
        return 0;
    }

    std::memset(out_endpoint, 0, sizeof(*out_endpoint));
    swc::MainNodeEndpoint endpoint;
    if (!swc::discover_main_node(
            swc::trim_utf8(client_name, swc::kDefaultClientName),
            options,
            &endpoint,
            error_message,
            error_message_capacity)) {
        return 0;
    }

    swc::copy_text(out_endpoint->host, sizeof(out_endpoint->host), endpoint.host);
    out_endpoint->port = endpoint.port;
    swc::copy_text(out_endpoint->source, sizeof(out_endpoint->source), endpoint.source);
    return 1;
}

int SWC_CALL swc_open_client(
    const char* host,
    std::uint16_t port,
    std::uint32_t timeout_ms,
    SwcClientHandle* out_handle,
    char* error_message,
    std::uint32_t error_message_capacity) {
    if (out_handle == nullptr) {
        swc::set_error(error_message, error_message_capacity, "out_handle is null");
        return 0;
    }

    *out_handle = nullptr;
    const std::string resolved_host = swc::trim_utf8(host);
    if (resolved_host.empty()) {
        swc::set_error(error_message, error_message_capacity, "host is empty");
        return 0;
    }

    auto session = std::make_unique<swc::ClientSession>();
    const std::uint16_t resolved_port = port != 0U ? port : swc::kDefaultTcpPort;
    const std::uint32_t resolved_timeout = timeout_ms != 0U ? timeout_ms : 5000U;
    if (!swc::open_client_socket(
            resolved_host,
            resolved_port,
            resolved_timeout,
            session.get(),
            error_message,
            error_message_capacity)) {
        return 0;
    }

    *out_handle = session.release();
    return 1;
}

int SWC_CALL swc_join_client(
    SwcClientHandle handle,
    const char* client_name,
    SwcResponse* out_response,
    char* error_message,
    std::uint32_t error_message_capacity) {
    if (handle == nullptr) {
        swc::set_error(error_message, error_message_capacity, "client handle is null");
        return 0;
    }
    if (out_response == nullptr) {
        swc::set_error(error_message, error_message_capacity, "out_response is null");
        return 0;
    }

    swc::clear_response(out_response);
    auto* session = reinterpret_cast<swc::ClientSession*>(handle);
    const std::string resolved_client_name = swc::trim_utf8(client_name, swc::kDefaultClientName);
    if (!swc::send_client_join(session->socket_handle, resolved_client_name, error_message, error_message_capacity)) {
        return 0;
    }

    swc::ClientResponseData decoded;
    if (!swc::receive_client_response(session->socket_handle, &decoded, error_message, error_message_capacity)) {
        return 0;
    }

    swc::fill_response(decoded, out_response);
    return 1;
}

int SWC_CALL swc_request_fixed_matrix_vector(
    SwcClientHandle handle,
    const SwcRequestOptions* options,
    const float* input_values,
    std::uint32_t value_count,
    SwcResponse* out_response,
    char* error_message,
    std::uint32_t error_message_capacity) {
    if (handle == nullptr) {
        swc::set_error(error_message, error_message_capacity, "client handle is null");
        return 0;
    }
    if (input_values == nullptr || value_count == 0U) {
        swc::set_error(error_message, error_message_capacity, "input_values are empty");
        return 0;
    }
    if (out_response == nullptr) {
        swc::set_error(error_message, error_message_capacity, "out_response is null");
        return 0;
    }

    swc::clear_response(out_response);
    auto* session = reinterpret_cast<swc::ClientSession*>(handle);

    const std::string client_name = swc::trim_utf8(
        options != nullptr ? options->client_name : nullptr,
        swc::kDefaultClientName);
    const std::string request_id = swc::trim_utf8(
        options != nullptr ? options->request_id : nullptr);
    const std::string object_id = swc::trim_utf8(
        options != nullptr ? options->object_id : nullptr);
    const std::string stream_id = swc::trim_utf8(
        options != nullptr ? options->stream_id : nullptr);
    const std::uint64_t timestamp_ms =
        options != nullptr && options->timestamp_ms != 0U ? options->timestamp_ms : swc::unix_time_ms();
    const std::uint32_t iteration_count =
        options != nullptr && options->iteration_count != 0U ? options->iteration_count : 1U;

    // The Windows frontend only needs to supply the 32K request vector; the
    // matrix itself stays on the cluster side.
    if (!swc::send_fixed_matrix_vector_request(
            session->socket_handle,
            client_name,
            request_id.empty() ? swc::make_request_id() : request_id,
            object_id,
            stream_id,
            timestamp_ms,
            iteration_count,
            input_values,
            value_count,
            error_message,
            error_message_capacity)) {
        return 0;
    }

    swc::ClientResponseData decoded;
    if (!swc::receive_client_response(session->socket_handle, &decoded, error_message, error_message_capacity)) {
        return 0;
    }

    swc::fill_response(decoded, out_response);
    return 1;
}

int SWC_CALL swc_request_free_content(
    SwcClientHandle handle,
    const SwcRequestOptions* options,
    const char* method,
    const char* content,
    SwcResponse* out_response,
    char* error_message,
    std::uint32_t error_message_capacity) {
    if (handle == nullptr) {
        swc::set_error(error_message, error_message_capacity, "client handle is null");
        return 0;
    }
    if (content == nullptr) {
        swc::set_error(error_message, error_message_capacity, "content is null");
        return 0;
    }
    if (out_response == nullptr) {
        swc::set_error(error_message, error_message_capacity, "out_response is null");
        return 0;
    }

    swc::clear_response(out_response);
    auto* session = reinterpret_cast<swc::ClientSession*>(handle);

    const std::string client_name = swc::trim_utf8(
        options != nullptr ? options->client_name : nullptr,
        swc::kDefaultClientName);
    const std::string request_id = swc::trim_utf8(
        options != nullptr ? options->request_id : nullptr);
    const std::string resolved_method = swc::trim_utf8(method, swc::kMethodFreeContent);
    const std::string object_id = swc::trim_utf8(
        options != nullptr ? options->object_id : nullptr);
    const std::string stream_id = swc::trim_utf8(
        options != nullptr ? options->stream_id : nullptr);
    const std::string resolved_content = content != nullptr ? content : "";
    const std::uint64_t timestamp_ms =
        options != nullptr && options->timestamp_ms != 0U ? options->timestamp_ms : swc::unix_time_ms();
    const std::uint32_t iteration_count =
        options != nullptr && options->iteration_count != 0U ? options->iteration_count : 1U;

    if (!swc::send_free_content_request(
            session->socket_handle,
            client_name,
            request_id.empty() ? swc::make_request_id() : request_id,
            resolved_method,
            object_id,
            stream_id,
            timestamp_ms,
            iteration_count,
            resolved_content,
            error_message,
            error_message_capacity)) {
        return 0;
    }

    swc::ClientResponseData decoded;
    if (!swc::receive_client_response(session->socket_handle, &decoded, error_message, error_message_capacity)) {
        return 0;
    }

    swc::fill_response(decoded, out_response);
    return 1;
}

void SWC_CALL swc_free_vector(SwcVectorBuffer* buffer) {
    if (buffer == nullptr) {
        return;
    }
    if (buffer->values != nullptr) {
        std::free(buffer->values);
        buffer->values = nullptr;
    }
    buffer->length = 0;
}

void SWC_CALL swc_reset_response(SwcResponse* response) {
    if (response == nullptr) {
        return;
    }
    if (response->output_vector.values != nullptr) {
        std::free(response->output_vector.values);
    }
    swc::clear_response(response);
}

void SWC_CALL swc_close_client(SwcClientHandle handle) {
    if (handle == nullptr) {
        return;
    }

    auto* session = reinterpret_cast<swc::ClientSession*>(handle);
    if (session->socket_handle != INVALID_SOCKET) {
        closesocket(session->socket_handle);
        session->socket_handle = INVALID_SOCKET;
    }
    delete session;
}

}  // extern "C"
