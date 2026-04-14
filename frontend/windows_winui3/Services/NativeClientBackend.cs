using System.Runtime.InteropServices;
using System.Text;

namespace SuperWebClient.WinUI3.Services;

public sealed class NativeClientBackend : IDisposable
{
    private const string BackendDllName = "superweb_client_backend.dll";
    private const ushort DefaultTcpPort = 52020;
    private const string DefaultClientName = "windows winui3 client";
    private const string DefaultFreeContentMethod = "free_content";
    private const int ErrorCapacity = 2048;

    private IntPtr _handle = IntPtr.Zero;

    public bool IsConnected => _handle != IntPtr.Zero;

    public async Task<ConnectionSummary> ConnectAsync(string clientName, string? hostOverride, int? portOverride)
    {
        return await Task.Run(() => Connect(clientName, hostOverride, portOverride));
    }

    public async Task<RequestSummary> SendFixedVectorAsync(
        string clientName,
        ulong vectorSeed,
        uint iterationCount,
        string? objectId,
        string? streamId)
    {
        return await Task.Run(() => SendFixedVector(clientName, vectorSeed, iterationCount, objectId, streamId));
    }

    public async Task<RequestSummary> SendFreeContentAsync(
        string clientName,
        string method,
        string content,
        uint iterationCount,
        string? objectId,
        string? streamId)
    {
        return await Task.Run(() => SendFreeContent(clientName, method, content, iterationCount, objectId, streamId));
    }

    public void Disconnect()
    {
        if (_handle != IntPtr.Zero)
        {
            swc_close_client(_handle);
            _handle = IntPtr.Zero;
        }
    }

    public void Dispose()
    {
        Disconnect();
    }

    private ConnectionSummary Connect(string clientName, string? hostOverride, int? portOverride)
    {
        EnsureBackendPresent();
        Disconnect();

        var resolvedClientName = string.IsNullOrWhiteSpace(clientName) ? DefaultClientName : clientName.Trim();
        string host;
        ushort port;
        string source;

        if (string.IsNullOrWhiteSpace(hostOverride))
        {
            var endpoint = CreateEndpoint();
            EnsureNativeCall(
                error => swc_discover_main_node(resolvedClientName, IntPtr.Zero, ref endpoint, error, ErrorCapacity),
                "discover the main node");
            host = DecodeUtf8(endpoint.host);
            port = endpoint.port == 0 ? DefaultTcpPort : endpoint.port;
            source = DecodeUtf8(endpoint.source);
        }
        else
        {
            host = hostOverride.Trim();
            port = portOverride.HasValue && portOverride.Value > 0 ? checked((ushort)portOverride.Value) : DefaultTcpPort;
            source = "manual";
        }

        EnsureNativeCall(
            error => swc_open_client(host, port, 5000U, out _handle, error, ErrorCapacity),
            "open the TCP client session");

        var joinResponse = CreateResponse();
        try
        {
            EnsureNativeCall(
                error => swc_join_client(_handle, resolvedClientName, ref joinResponse, error, ErrorCapacity),
                "send CLIENT_JOIN");
            if (joinResponse.status_code != 200)
            {
                throw new InvalidOperationException(DecodeUtf8(joinResponse.error_message));
            }

            return new ConnectionSummary(
                Host: host,
                Port: port,
                Source: string.IsNullOrWhiteSpace(source) ? "discovery" : source,
                WorkerCount: joinResponse.worker_count,
                ClientCount: joinResponse.client_count,
                ClientId: DecodeUtf8(joinResponse.client_id));
        }
        finally
        {
            swc_reset_response(ref joinResponse);
        }
    }

    private RequestSummary SendFixedVector(
        string clientName,
        ulong vectorSeed,
        uint iterationCount,
        string? objectId,
        string? streamId)
    {
        EnsureConnected();

        var vectorBuffer = new SwcVectorBuffer();
        var response = CreateResponse();
        try
        {
            EnsureNativeCall(
                error => swc_generate_default_vector(vectorSeed, out vectorBuffer, error, ErrorCapacity),
                "generate the deterministic 32K request vector");

            using var options = new RequestOptionsScope(
                string.IsNullOrWhiteSpace(clientName) ? DefaultClientName : clientName.Trim(),
                iterationCount,
                objectId,
                streamId);
            var nativeOptions = options.Value;

            EnsureNativeCall(
                error => swc_request_fixed_matrix_vector(
                    _handle,
                    ref nativeOptions,
                    vectorBuffer.values,
                    vectorBuffer.length,
                    ref response,
                    error,
                    ErrorCapacity),
                "send the fixed-matrix-vector request");

            return BuildRequestSummary(response);
        }
        finally
        {
            swc_free_vector(ref vectorBuffer);
            swc_reset_response(ref response);
        }
    }

    private RequestSummary SendFreeContent(
        string clientName,
        string method,
        string content,
        uint iterationCount,
        string? objectId,
        string? streamId)
    {
        EnsureConnected();

        var response = CreateResponse();
        try
        {
            using var options = new RequestOptionsScope(
                string.IsNullOrWhiteSpace(clientName) ? DefaultClientName : clientName.Trim(),
                iterationCount,
                objectId,
                streamId);
            var nativeOptions = options.Value;

            var resolvedMethod = string.IsNullOrWhiteSpace(method) ? DefaultFreeContentMethod : method.Trim();
            EnsureNativeCall(
                error => swc_request_free_content(
                    _handle,
                    ref nativeOptions,
                    resolvedMethod,
                    content ?? string.Empty,
                    ref response,
                    error,
                    ErrorCapacity),
                "send the free-content request");

            return BuildRequestSummary(response);
        }
        finally
        {
            swc_reset_response(ref response);
        }
    }

    private static RequestSummary BuildRequestSummary(SwcResponse response)
    {
        return new RequestSummary(
            RequestId: DecodeUtf8(response.request_id),
            Method: DecodeUtf8(response.method),
            StatusCode: response.status_code,
            ErrorMessage: DecodeUtf8(response.error_message),
            WorkerCount: response.worker_count,
            ClientCount: response.client_count,
            ClientId: DecodeUtf8(response.client_id),
            IterationCount: response.iteration_count,
            OutputValues: CopyFloatValues(response.output_vector.values, response.output_vector.length));
    }

    private void EnsureConnected()
    {
        EnsureBackendPresent();
        if (!IsConnected)
        {
            throw new InvalidOperationException("Not connected yet. Connect or discover the main node first.");
        }
    }

    private static void EnsureBackendPresent()
    {
        var dllPath = Path.Combine(AppContext.BaseDirectory, BackendDllName);
        if (!File.Exists(dllPath))
        {
            throw new FileNotFoundException(
                $"The native backend DLL was not found at '{dllPath}'. Build backend/windows_native first so WinUI3 can load it.",
                dllPath);
        }
    }

    private static void EnsureNativeCall(Func<byte[], int> nativeCall, string action)
    {
        var error = CreateErrorBuffer();
        try
        {
            if (nativeCall(error) == 0)
            {
                var detail = DecodeUtf8(error);
                if (string.IsNullOrWhiteSpace(detail))
                {
                    detail = $"Unable to {action}.";
                }

                throw new InvalidOperationException(detail);
            }
        }
        catch (DllNotFoundException ex)
        {
            throw new InvalidOperationException($"Unable to load '{BackendDllName}'. {ex.Message}", ex);
        }
        catch (EntryPointNotFoundException ex)
        {
            throw new InvalidOperationException(
                $"The native backend is out of date for '{action}'. Rebuild backend/windows_native first.",
                ex);
        }
    }

    private static byte[] CreateErrorBuffer()
    {
        return new byte[ErrorCapacity];
    }

    private static SwcEndpoint CreateEndpoint()
    {
        return new SwcEndpoint
        {
            host = new byte[256],
            source = new byte[32],
        };
    }

    private static SwcResponse CreateResponse()
    {
        return new SwcResponse
        {
            client_id = new byte[64],
            request_id = new byte[128],
            method = new byte[128],
            object_id = new byte[128],
            stream_id = new byte[128],
            error_message = new byte[512],
        };
    }

    private static float[] CopyFloatValues(IntPtr valuesPointer, uint length)
    {
        if (valuesPointer == IntPtr.Zero || length == 0)
        {
            return Array.Empty<float>();
        }

        var values = new float[length];
        Marshal.Copy(valuesPointer, values, 0, checked((int)length));
        return values;
    }

    private static string DecodeUtf8(byte[] raw)
    {
        var zeroIndex = Array.IndexOf(raw, (byte)0);
        var length = zeroIndex >= 0 ? zeroIndex : raw.Length;
        return Encoding.UTF8.GetString(raw, 0, length);
    }

    [DllImport(BackendDllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int swc_generate_default_vector(
        ulong seed,
        out SwcVectorBuffer out_vector,
        byte[] error_message,
        uint error_message_capacity);

    [DllImport(BackendDllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int swc_discover_main_node(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string client_name,
        IntPtr options,
        ref SwcEndpoint out_endpoint,
        byte[] error_message,
        uint error_message_capacity);

    [DllImport(BackendDllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int swc_open_client(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string host,
        ushort port,
        uint timeout_ms,
        out IntPtr out_handle,
        byte[] error_message,
        uint error_message_capacity);

    [DllImport(BackendDllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int swc_join_client(
        IntPtr handle,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string client_name,
        ref SwcResponse out_response,
        byte[] error_message,
        uint error_message_capacity);

    [DllImport(BackendDllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int swc_request_fixed_matrix_vector(
        IntPtr handle,
        ref SwcRequestOptions options,
        IntPtr input_values,
        uint value_count,
        ref SwcResponse out_response,
        byte[] error_message,
        uint error_message_capacity);

    [DllImport(BackendDllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int swc_request_free_content(
        IntPtr handle,
        ref SwcRequestOptions options,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string method,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string content,
        ref SwcResponse out_response,
        byte[] error_message,
        uint error_message_capacity);

    [DllImport(BackendDllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void swc_reset_response(ref SwcResponse response);

    [DllImport(BackendDllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void swc_free_vector(ref SwcVectorBuffer buffer);

    [DllImport(BackendDllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void swc_close_client(IntPtr handle);

    [StructLayout(LayoutKind.Sequential)]
    private struct SwcEndpoint
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)]
        public byte[] host;

        public ushort port;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[] source;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SwcRequestOptions
    {
        public IntPtr client_name;
        public IntPtr request_id;
        public IntPtr object_id;
        public IntPtr stream_id;
        public ulong timestamp_ms;
        public uint iteration_count;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SwcVectorBuffer
    {
        public IntPtr values;
        public uint length;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SwcResponse
    {
        public int status_code;
        public ulong timestamp_ms;
        public uint output_length;
        public uint worker_count;
        public uint client_count;
        public uint iteration_count;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)]
        public byte[] client_id;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 128)]
        public byte[] request_id;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 128)]
        public byte[] method;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 128)]
        public byte[] object_id;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 128)]
        public byte[] stream_id;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 512)]
        public byte[] error_message;

        public SwcVectorBuffer output_vector;
    }

    private sealed class RequestOptionsScope : IDisposable
    {
        private readonly List<IntPtr> _allocated = [];

        public RequestOptionsScope(string clientName, uint iterationCount, string? objectId, string? streamId)
        {
            Value = new SwcRequestOptions
            {
                client_name = Alloc(clientName),
                request_id = Alloc($"winui3-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}"),
                object_id = Alloc(objectId),
                stream_id = Alloc(streamId),
                timestamp_ms = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                iteration_count = iterationCount == 0 ? 1U : iterationCount,
            };
        }

        public SwcRequestOptions Value { get; }

        public void Dispose()
        {
            foreach (var pointer in _allocated)
            {
                if (pointer != IntPtr.Zero)
                {
                    Marshal.FreeCoTaskMem(pointer);
                }
            }
        }

        private IntPtr Alloc(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return IntPtr.Zero;
            }

            var pointer = Marshal.StringToCoTaskMemUTF8(value.Trim());
            _allocated.Add(pointer);
            return pointer;
        }
    }
}

public sealed record ConnectionSummary(
    string Host,
    ushort Port,
    string Source,
    uint WorkerCount,
    uint ClientCount,
    string ClientId);

public sealed record RequestSummary(
    string RequestId,
    string Method,
    int StatusCode,
    string ErrorMessage,
    uint WorkerCount,
    uint ClientCount,
    string ClientId,
    uint IterationCount,
    IReadOnlyList<float> OutputValues);
