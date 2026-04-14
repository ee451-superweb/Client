#include "backend_internal.h"

#include <algorithm>
#include <cstddef>
#include <cstring>
#include <string_view>
#include <vector>

namespace swc {

namespace {

constexpr std::uint8_t kWireVarint = 0;
constexpr std::uint8_t kWireLengthDelimited = 2;

constexpr std::uint32_t kEnvelopeFieldKind = 1;
constexpr std::uint32_t kEnvelopeFieldClientJoin = 6;
constexpr std::uint32_t kEnvelopeFieldClientRequest = 7;
constexpr std::uint32_t kEnvelopeFieldClientResponse = 8;

constexpr std::uint32_t kMessageClientJoin = 5;
constexpr std::uint32_t kMessageClientRequest = 6;
constexpr std::uint32_t kMessageClientResponse = 7;

bool send_all(SOCKET socket_handle, const std::uint8_t* data, std::size_t size, char* error_message, std::uint32_t error_message_capacity) {
    std::size_t sent = 0;
    while (sent < size) {
        const int result = send(
            socket_handle,
            reinterpret_cast<const char*>(data + sent),
            static_cast<int>(size - sent),
            0);
        if (result == SOCKET_ERROR) {
            set_error(error_message, error_message_capacity, "send() failed on the client socket");
            return false;
        }
        if (result == 0) {
            set_error(error_message, error_message_capacity, "client socket closed while sending");
            return false;
        }
        sent += static_cast<std::size_t>(result);
    }
    return true;
}

bool recv_exactly(SOCKET socket_handle, std::uint8_t* data, std::size_t size, char* error_message, std::uint32_t error_message_capacity) {
    std::size_t received = 0;
    while (received < size) {
        const int result = recv(
            socket_handle,
            reinterpret_cast<char*>(data + received),
            static_cast<int>(size - received),
            0);
        if (result == SOCKET_ERROR) {
            set_error(error_message, error_message_capacity, "recv() failed on the client socket");
            return false;
        }
        if (result == 0) {
            set_error(error_message, error_message_capacity, "client socket closed while receiving");
            return false;
        }
        received += static_cast<std::size_t>(result);
    }
    return true;
}

void append_varint(std::vector<std::uint8_t>* output, std::uint64_t value) {
    while (true) {
        std::uint8_t byte = static_cast<std::uint8_t>(value & 0x7FU);
        value >>= 7U;
        if (value != 0U) {
            output->push_back(static_cast<std::uint8_t>(byte | 0x80U));
        } else {
            output->push_back(byte);
            return;
        }
    }
}

bool read_varint(const std::vector<std::uint8_t>& input, std::size_t* offset, std::uint64_t* value) {
    std::uint64_t decoded = 0;
    std::uint32_t shift = 0;
    while (*offset < input.size()) {
        const std::uint8_t byte = input[*offset];
        *offset += 1U;
        decoded |= static_cast<std::uint64_t>(byte & 0x7FU) << shift;
        if ((byte & 0x80U) == 0U) {
            *value = decoded;
            return true;
        }
        shift += 7U;
        if (shift > 63U) {
            return false;
        }
    }
    return false;
}

void append_key(std::vector<std::uint8_t>* output, std::uint32_t field_number, std::uint8_t wire_type) {
    append_varint(output, (static_cast<std::uint64_t>(field_number) << 3U) | wire_type);
}

void append_uint_field(std::vector<std::uint8_t>* output, std::uint32_t field_number, std::uint64_t value) {
    append_key(output, field_number, kWireVarint);
    append_varint(output, value);
}

void append_string_field(std::vector<std::uint8_t>* output, std::uint32_t field_number, std::string_view value) {
    append_key(output, field_number, kWireLengthDelimited);
    append_varint(output, value.size());
    output->insert(output->end(), value.begin(), value.end());
}

void append_bytes_field(std::vector<std::uint8_t>* output, std::uint32_t field_number, const std::uint8_t* data, std::size_t size) {
    append_key(output, field_number, kWireLengthDelimited);
    append_varint(output, size);
    output->insert(output->end(), data, data + size);
}

void append_message_field(std::vector<std::uint8_t>* output, std::uint32_t field_number, const std::vector<std::uint8_t>& payload) {
    append_bytes_field(output, field_number, payload.data(), payload.size());
}

bool skip_field(
    const std::vector<std::uint8_t>& input,
    std::size_t* offset,
    std::uint8_t wire_type,
    char* error_message,
    std::uint32_t error_message_capacity) {
    if (wire_type == kWireVarint) {
        std::uint64_t ignored = 0;
        if (!read_varint(input, offset, &ignored)) {
            set_error(error_message, error_message_capacity, "truncated protobuf varint field");
            return false;
        }
        return true;
    }
    if (wire_type == kWireLengthDelimited) {
        std::uint64_t length = 0;
        if (!read_varint(input, offset, &length)) {
            set_error(error_message, error_message_capacity, "truncated protobuf length field");
            return false;
        }
        if (*offset + length > input.size()) {
            set_error(error_message, error_message_capacity, "protobuf field payload exceeds message size");
            return false;
        }
        *offset += static_cast<std::size_t>(length);
        return true;
    }
    set_error(error_message, error_message_capacity, "unsupported protobuf wire type in client backend");
    return false;
}

bool read_length_delimited(
    const std::vector<std::uint8_t>& input,
    std::size_t* offset,
    std::vector<std::uint8_t>* output,
    char* error_message,
    std::uint32_t error_message_capacity) {
    std::uint64_t length = 0;
    if (!read_varint(input, offset, &length)) {
        set_error(error_message, error_message_capacity, "truncated protobuf length field");
        return false;
    }
    if (*offset + length > input.size()) {
        set_error(error_message, error_message_capacity, "protobuf field payload exceeds message size");
        return false;
    }
    output->assign(
        input.begin() + static_cast<std::ptrdiff_t>(*offset),
        input.begin() + static_cast<std::ptrdiff_t>(*offset + length));
    *offset += static_cast<std::size_t>(length);
    return true;
}

bool parse_client_response_payload(
    const std::vector<std::uint8_t>& payload,
    ClientResponseData* decoded,
    char* error_message,
    std::uint32_t error_message_capacity) {
    std::size_t offset = 0;
    while (offset < payload.size()) {
        std::uint64_t key = 0;
        if (!read_varint(payload, &offset, &key)) {
            set_error(error_message, error_message_capacity, "truncated client response protobuf key");
            return false;
        }

        const std::uint32_t field_number = static_cast<std::uint32_t>(key >> 3U);
        const std::uint8_t wire_type = static_cast<std::uint8_t>(key & 0x07U);

        if (field_number == 1U || field_number == 2U || field_number == 3U || field_number == 4U || field_number == 7U) {
            std::vector<std::uint8_t> raw;
            if (!read_length_delimited(payload, &offset, &raw, error_message, error_message_capacity)) {
                return false;
            }
            const std::string value(raw.begin(), raw.end());
            if (field_number == 1U) {
                decoded->request_id = value;
            } else if (field_number == 2U) {
                decoded->method = value;
            } else if (field_number == 3U) {
                decoded->object_id = value;
            } else if (field_number == 4U) {
                decoded->stream_id = value;
            } else {
                decoded->error_message = value;
            }
            continue;
        }

        if (field_number == 12U) {
            std::vector<std::uint8_t> raw;
            if (!read_length_delimited(payload, &offset, &raw, error_message, error_message_capacity)) {
                return false;
            }
            decoded->client_id.assign(raw.begin(), raw.end());
            continue;
        }

        if (field_number == 9U) {
            std::vector<std::uint8_t> raw;
            if (!read_length_delimited(payload, &offset, &raw, error_message, error_message_capacity)) {
                return false;
            }
            if (raw.size() % sizeof(float) != 0U) {
                set_error(error_message, error_message_capacity, "output vector byte length is not divisible by 4");
                return false;
            }
            decoded->output_values.resize(raw.size() / sizeof(float));
            std::memcpy(decoded->output_values.data(), raw.data(), raw.size());
            continue;
        }

        if (field_number == 5U || field_number == 6U || field_number == 8U || field_number == 10U || field_number == 11U || field_number == 13U) {
            std::uint64_t value = 0;
            if (wire_type != kWireVarint || !read_varint(payload, &offset, &value)) {
                set_error(error_message, error_message_capacity, "invalid protobuf varint field in client response");
                return false;
            }
            if (field_number == 5U) {
                decoded->timestamp_ms = value;
            } else if (field_number == 6U) {
                decoded->status_code = static_cast<std::int32_t>(value);
            } else if (field_number == 8U) {
                if (value != decoded->output_values.size() && !decoded->output_values.empty()) {
                    set_error(error_message, error_message_capacity, "output_length does not match decoded response vector size");
                    return false;
                }
            } else if (field_number == 10U) {
                decoded->worker_count = static_cast<std::uint32_t>(value);
            } else if (field_number == 11U) {
                decoded->client_count = static_cast<std::uint32_t>(value);
            } else {
                decoded->iteration_count = static_cast<std::uint32_t>(value);
            }
            continue;
        }

        if (!skip_field(payload, &offset, wire_type, error_message, error_message_capacity)) {
            return false;
        }
    }
    return true;
}

bool parse_client_response_envelope(
    const std::vector<std::uint8_t>& envelope,
    ClientResponseData* decoded,
    char* error_message,
    std::uint32_t error_message_capacity) {
    std::size_t offset = 0;
    std::uint32_t kind = 0;
    std::vector<std::uint8_t> response_payload;

    while (offset < envelope.size()) {
        std::uint64_t key = 0;
        if (!read_varint(envelope, &offset, &key)) {
            set_error(error_message, error_message_capacity, "truncated runtime envelope key");
            return false;
        }

        const std::uint32_t field_number = static_cast<std::uint32_t>(key >> 3U);
        const std::uint8_t wire_type = static_cast<std::uint8_t>(key & 0x07U);

        if (field_number == kEnvelopeFieldKind) {
            std::uint64_t value = 0;
            if (wire_type != kWireVarint || !read_varint(envelope, &offset, &value)) {
                set_error(error_message, error_message_capacity, "runtime envelope kind is invalid");
                return false;
            }
            kind = static_cast<std::uint32_t>(value);
            continue;
        }

        if (field_number == kEnvelopeFieldClientResponse) {
            if (!read_length_delimited(envelope, &offset, &response_payload, error_message, error_message_capacity)) {
                return false;
            }
            continue;
        }

        if (!skip_field(envelope, &offset, wire_type, error_message, error_message_capacity)) {
            return false;
        }
    }

    if (kind != kMessageClientResponse || response_payload.empty()) {
        set_error(error_message, error_message_capacity, "expected CLIENT_RESPONSE from main node");
        return false;
    }

    return parse_client_response_payload(response_payload, decoded, error_message, error_message_capacity);
}

std::vector<std::uint8_t> build_client_join_envelope(const std::string& client_name) {
    std::vector<std::uint8_t> join_payload;
    append_string_field(&join_payload, 1U, client_name);

    std::vector<std::uint8_t> envelope;
    append_uint_field(&envelope, kEnvelopeFieldKind, kMessageClientJoin);
    append_message_field(&envelope, kEnvelopeFieldClientJoin, join_payload);
    return envelope;
}

std::vector<std::uint8_t> build_client_request_envelope(
    const std::string& client_name,
    const std::string& request_id,
    const std::string& method,
    const std::string& object_id,
    const std::string& stream_id,
    std::uint64_t timestamp_ms,
    std::uint32_t iteration_count,
    const std::uint8_t* payload_data,
    std::size_t payload_size,
    std::uint32_t payload_length) {
    std::vector<std::uint8_t> request_payload;
    append_string_field(&request_payload, 1U, request_id);
    append_string_field(&request_payload, 2U, client_name);
    append_string_field(&request_payload, 3U, method);
    append_string_field(&request_payload, 4U, object_id);
    append_string_field(&request_payload, 5U, stream_id);
    append_uint_field(&request_payload, 6U, timestamp_ms);
    append_uint_field(&request_payload, 7U, payload_length);
    append_bytes_field(&request_payload, 8U, payload_data, payload_size);
    append_uint_field(&request_payload, 9U, iteration_count);

    std::vector<std::uint8_t> envelope;
    append_uint_field(&envelope, kEnvelopeFieldKind, kMessageClientRequest);
    append_message_field(&envelope, kEnvelopeFieldClientRequest, request_payload);
    return envelope;
}

bool send_framed_message(
    SOCKET socket_handle,
    const std::vector<std::uint8_t>& payload,
    char* error_message,
    std::uint32_t error_message_capacity) {
    const std::uint32_t payload_size = static_cast<std::uint32_t>(payload.size());
    const std::uint32_t network_size = htonl(payload_size);
    if (!send_all(socket_handle, reinterpret_cast<const std::uint8_t*>(&network_size), sizeof(network_size), error_message, error_message_capacity)) {
        return false;
    }
    return send_all(socket_handle, payload.data(), payload.size(), error_message, error_message_capacity);
}

bool recv_framed_message(
    SOCKET socket_handle,
    std::vector<std::uint8_t>* payload,
    char* error_message,
    std::uint32_t error_message_capacity) {
    std::uint32_t network_size = 0;
    if (!recv_exactly(socket_handle, reinterpret_cast<std::uint8_t*>(&network_size), sizeof(network_size), error_message, error_message_capacity)) {
        return false;
    }

    const std::uint32_t payload_size = ntohl(network_size);
    if (payload_size == 0U || payload_size > kMaxMessageSize) {
        set_error(error_message, error_message_capacity, "runtime message size is invalid");
        return false;
    }

    payload->assign(payload_size, 0);
    return recv_exactly(socket_handle, payload->data(), payload->size(), error_message, error_message_capacity);
}

}  // namespace

bool send_client_join(
    SOCKET socket_handle,
    const std::string& client_name,
    char* error_message,
    std::uint32_t error_message_capacity) {
    return send_framed_message(
        socket_handle,
        build_client_join_envelope(client_name),
        error_message,
        error_message_capacity);
}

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
    std::uint32_t error_message_capacity) {
    return send_framed_message(
        socket_handle,
        build_client_request_envelope(
            client_name,
            request_id,
            kMethodFixedMatrixVectorMultiplication,
            object_id,
            stream_id,
            timestamp_ms,
            iteration_count,
            reinterpret_cast<const std::uint8_t*>(values),
            static_cast<std::size_t>(value_count) * sizeof(float),
            value_count),
        error_message,
        error_message_capacity);
}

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
    std::uint32_t error_message_capacity) {
    return send_framed_message(
        socket_handle,
        build_client_request_envelope(
            client_name,
            request_id,
            method,
            object_id,
            stream_id,
            timestamp_ms,
            iteration_count,
            reinterpret_cast<const std::uint8_t*>(content.data()),
            content.size(),
            static_cast<std::uint32_t>(content.size())),
        error_message,
        error_message_capacity);
}

bool receive_client_response(
    SOCKET socket_handle,
    ClientResponseData* response,
    char* error_message,
    std::uint32_t error_message_capacity) {
    if (response == nullptr) {
        set_error(error_message, error_message_capacity, "response output is null");
        return false;
    }

    *response = ClientResponseData{};
    std::vector<std::uint8_t> envelope;
    if (!recv_framed_message(socket_handle, &envelope, error_message, error_message_capacity)) {
        return false;
    }
    return parse_client_response_envelope(envelope, response, error_message, error_message_capacity);
}

}  // namespace swc
