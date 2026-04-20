import Foundation

enum BridgeClientError: LocalizedError {
    case invalidURL
    case invalidResponse
    case bridge(String)

    var errorDescription: String? {
        switch self {
        case .invalidURL:
            return "Bridge URL is invalid."
        case .invalidResponse:
            return "Bridge returned an invalid response."
        case .bridge(let message):
            return message
        }
    }
}

private struct BridgeEnvelope<Response: Decodable>: Decodable {
    let ok: Bool
    let data: Response?
    let error: String?
}

private struct EmptyBody: Encodable {}
private struct EmptyData: Decodable {}

struct BridgeClient {
    let baseURLString: String

    private var decoder: JSONDecoder {
        let decoder = JSONDecoder()
        decoder.keyDecodingStrategy = .convertFromSnakeCase
        return decoder
    }

    private var encoder: JSONEncoder {
        let encoder = JSONEncoder()
        encoder.keyEncodingStrategy = .convertToSnakeCase
        return encoder
    }

    private func buildURL(path: String) throws -> URL {
        guard let baseURL = URL(string: baseURLString) else {
            throw BridgeClientError.invalidURL
        }
        return baseURL.appendingPathComponent(path)
    }

    private func send<Response: Decodable, Body: Encodable>(
        path: String,
        method: String,
        body: Body?
    ) async throws -> Response {
        let url = try buildURL(path: path)
        var request = URLRequest(url: url)
        request.httpMethod = method
        request.timeoutInterval = 90
        request.setValue("application/json", forHTTPHeaderField: "Content-Type")

        if let body {
            request.httpBody = try encoder.encode(body)
        }

        let (data, rawResponse) = try await URLSession.shared.data(for: request)
        guard let httpResponse = rawResponse as? HTTPURLResponse else {
            throw BridgeClientError.invalidResponse
        }

        let envelope = try decoder.decode(BridgeEnvelope<Response>.self, from: data)
        if httpResponse.statusCode >= 400 || envelope.ok == false {
            throw BridgeClientError.bridge(envelope.error ?? "Bridge request failed.")
        }

        guard let response = envelope.data else {
            throw BridgeClientError.invalidResponse
        }
        return response
    }

    func health() async throws -> BridgeHealth {
        try await send(path: "api/health", method: "GET", body: Optional<EmptyBody>.none)
    }

    func methods() async throws -> [MethodDescriptor] {
        try await send(path: "api/methods", method: "GET", body: Optional<EmptyBody>.none)
    }

    func discover(_ payload: DiscoveryPayload) async throws -> DiscoveryResponse {
        try await send(path: "api/discover", method: "POST", body: payload)
    }

    func connect(_ payload: ConnectPayload) async throws -> ConnectionSummary {
        try await send(path: "api/connect", method: "POST", body: payload)
    }

    func disconnect() async throws {
        _ = try await send(path: "api/disconnect", method: "POST", body: EmptyBody()) as EmptyData
    }

    func sendGemv(_ payload: GemvRequestPayload) async throws -> RequestExecutionSummary {
        try await send(path: "api/request/gemv", method: "POST", body: payload)
    }

    func sendConv2D(_ payload: Conv2DRequestPayload) async throws -> RequestExecutionSummary {
        try await send(path: "api/request/conv2d", method: "POST", body: payload)
    }

    func sendCustom(_ payload: CustomRequestPayload) async throws -> RequestExecutionSummary {
        try await send(path: "api/request/free-content", method: "POST", body: payload)
    }
}
