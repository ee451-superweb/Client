using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace SuperWebClient.WinUI3.Services;

public sealed class NativeClientBackend : IDisposable
{
    private const string BackendDllName = "superweb_client_backend.dll";
    private const ushort DefaultTcpPort = 52020;
    private const string DefaultClientName = "windows winui3 client";
    private const string DefaultFreeContentMethod = "free_content";
    private const int ErrorCapacity = 2048;
    private const uint SmallVectorLength = 4096;
    private const uint MidVectorLength = 16384;
    private const uint LargeVectorLength = 32768;
    private const double ArtifactTransferTimeoutSeconds = 30.0;

    private static readonly SwcRequestAcceptedCallback RequestAcceptedCallbackThunk = HandleRequestAccepted;

    private IntPtr _handle = IntPtr.Zero;

    public bool IsConnected => _handle != IntPtr.Zero;

    public async Task<ConnectionSummary> ConnectAsync(string clientName, string? hostOverride, int? portOverride)
    {
        return await Task.Run(() => Connect(clientName, hostOverride, portOverride));
    }

    public async Task<RequestSummary> SendFixedVectorAsync(
        string clientName,
        string size,
        ulong vectorSeed,
        uint iterationCount,
        string? objectId,
        string? streamId,
        Action<RequestAcceptedSummary>? onAccepted = null)
    {
        return await Task.Run(() => SendFixedVector(clientName, size, vectorSeed, iterationCount, objectId, streamId, onAccepted));
    }

    public async Task<RequestSummary> SendFreeContentAsync(
        string clientName,
        string method,
        string content,
        uint iterationCount,
        string? objectId,
        string? streamId,
        Action<RequestAcceptedSummary>? onAccepted = null)
    {
        return await Task.Run(() => SendFreeContent(clientName, method, content, iterationCount, objectId, streamId, onAccepted));
    }

    public async Task<RequestSummary> SendConv2dAsync(
        string clientName,
        string size,
        Conv2dRequestShape shape,
        uint iterationCount,
        string? objectId,
        string? streamId,
        Action<RequestAcceptedSummary>? onAccepted = null)
    {
        return await Task.Run(() => SendConv2d(clientName, size, shape, iterationCount, objectId, streamId, onAccepted));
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
            error => swc_open_client(host, port, 30000U, out _handle, error, ErrorCapacity),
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
        string size,
        ulong vectorSeed,
        uint iterationCount,
        string? objectId,
        string? streamId,
        Action<RequestAcceptedSummary>? onAccepted)
    {
        EnsureConnected();

        var resolvedSize = NormalizeGemvSize(size);
        var vectorLength = ResolveGemvVectorLength(resolvedSize);
        var vectorBuffer = new SwcVectorBuffer();
        var response = CreateResponse();
        GCHandle callbackHandle = default;
        try
        {
            EnsureNativeCall(
                error => swc_generate_default_vector(vectorSeed, vectorLength, out vectorBuffer, error, ErrorCapacity),
                "generate the deterministic request vector");

            using var options = new RequestOptionsScope(
                string.IsNullOrWhiteSpace(clientName) ? DefaultClientName : clientName.Trim(),
                iterationCount,
                objectId,
                streamId);
            var nativeOptions = options.Value;
            var callbackUserData = PrepareAcceptedCallback(onAccepted, out callbackHandle);

            EnsureNativeCall(
                error => swc_request_gemv(
                    _handle,
                    ref nativeOptions,
                    resolvedSize,
                    vectorBuffer.values,
                    vectorBuffer.length,
                    ref response,
                    onAccepted is null ? null : RequestAcceptedCallbackThunk,
                    callbackUserData,
                    error,
                    ErrorCapacity),
                "send the fixed-matrix-vector request");

            return BuildRequestSummary(response);
        }
        finally
        {
            if (callbackHandle.IsAllocated)
            {
                callbackHandle.Free();
            }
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
        string? streamId,
        Action<RequestAcceptedSummary>? onAccepted)
    {
        EnsureConnected();

        var response = CreateResponse();
        GCHandle callbackHandle = default;
        try
        {
            using var options = new RequestOptionsScope(
                string.IsNullOrWhiteSpace(clientName) ? DefaultClientName : clientName.Trim(),
                iterationCount,
                objectId,
                streamId);
            var nativeOptions = options.Value;

            var resolvedMethod = string.IsNullOrWhiteSpace(method) ? DefaultFreeContentMethod : method.Trim();
            var callbackUserData = PrepareAcceptedCallback(onAccepted, out callbackHandle);
            EnsureNativeCall(
                error => swc_request_free_content(
                    _handle,
                    ref nativeOptions,
                    resolvedMethod,
                    content ?? string.Empty,
                    ref response,
                    onAccepted is null ? null : RequestAcceptedCallbackThunk,
                    callbackUserData,
                    error,
                    ErrorCapacity),
                "send the free-content request");

            return BuildRequestSummary(response);
        }
        finally
        {
            if (callbackHandle.IsAllocated)
            {
                callbackHandle.Free();
            }
            swc_reset_response(ref response);
        }
    }

    private RequestSummary SendConv2d(
        string clientName,
        string size,
        Conv2dRequestShape shape,
        uint iterationCount,
        string? objectId,
        string? streamId,
        Action<RequestAcceptedSummary>? onAccepted)
    {
        EnsureConnected();

        var response = CreateResponse();
        GCHandle callbackHandle = default;
        try
        {
            using var options = new RequestOptionsScope(
                string.IsNullOrWhiteSpace(clientName) ? DefaultClientName : clientName.Trim(),
                iterationCount,
                objectId,
                streamId);
            var nativeOptions = options.Value;
            var nativeShape = new SwcConv2dShape
            {
                tensor_h = shape.TensorH,
                tensor_w = shape.TensorW,
                channels_in = shape.ChannelsIn,
                channels_out = shape.ChannelsOut,
                kernel_size = shape.KernelSize,
                padding = shape.Padding,
                stride = shape.Stride,
            };

            var callbackUserData = PrepareAcceptedCallback(onAccepted, out callbackHandle);
            EnsureNativeCall(
                error => swc_request_conv2d(
                    _handle,
                    ref nativeOptions,
                    string.IsNullOrWhiteSpace(size) ? "small" : size.Trim(),
                    ref nativeShape,
                    ref response,
                    onAccepted is null ? null : RequestAcceptedCallbackThunk,
                    callbackUserData,
                    error,
                    ErrorCapacity),
                "send the conv2d request");

            return BuildRequestSummary(response);
        }
        finally
        {
            if (callbackHandle.IsAllocated)
            {
                callbackHandle.Free();
            }
            swc_reset_response(ref response);
        }
    }

    private static RequestSummary BuildRequestSummary(SwcResponse response)
    {
        var method = DecodeUtf8(response.method);
        var requestId = DecodeUtf8(response.request_id);
        var artifactId = DecodeUtf8(response.result_artifact.artifact_id);
        var artifact = string.IsNullOrWhiteSpace(artifactId)
            ? null
            : new RequestArtifact(
                ArtifactId: artifactId,
                ContentType: DecodeUtf8(response.result_artifact.content_type),
                SizeBytes: response.result_artifact.size_bytes,
                ProducerNodeId: DecodeUtf8(response.result_artifact.producer_node_id),
                TransferHost: DecodeUtf8(response.result_artifact.transfer_host),
                TransferPort: response.result_artifact.transfer_port,
                ChunkSize: response.result_artifact.chunk_size,
                Ready: response.result_artifact.ready != 0);

        var artifactDownload = TryDownloadArtifact(method, requestId, artifact);
        return new RequestSummary(
            RequestId: requestId,
            Method: method,
            Size: DecodeUtf8(response.size),
            ObjectId: DecodeUtf8(response.object_id),
            StreamId: DecodeUtf8(response.stream_id),
            TaskId: DecodeUtf8(response.task_id),
            StatusCode: response.status_code,
            ErrorMessage: DecodeUtf8(response.error_message),
            OutputText: DecodeUtf8(response.output_text),
            OutputLength: response.output_length,
            WorkerCount: response.worker_count,
            ClientCount: response.client_count,
            ClientId: DecodeUtf8(response.client_id),
            IterationCount: response.iteration_count,
            ElapsedMs: response.elapsed_ms,
            OutputValues: CopyFloatValues(response.output_vector.values, response.output_vector.length),
            ResultArtifact: artifact,
            LocalArtifactPath: artifactDownload.LocalPath,
            ArtifactDownloaded: artifactDownload.Downloaded,
            ArtifactDownloadError: artifactDownload.ErrorMessage);
    }

    private static IntPtr PrepareAcceptedCallback(Action<RequestAcceptedSummary>? onAccepted, out GCHandle callbackHandle)
    {
        callbackHandle = default;
        if (onAccepted is null)
        {
            return IntPtr.Zero;
        }

        callbackHandle = GCHandle.Alloc(new RequestAcceptedCallbackState(onAccepted));
        return GCHandle.ToIntPtr(callbackHandle);
    }

    private static void HandleRequestAccepted(
        IntPtr requestId,
        IntPtr taskId,
        IntPtr method,
        IntPtr size,
        IntPtr objectId,
        IntPtr clientId,
        ulong acceptedTimestampMs,
        IntPtr userData)
    {
        if (userData == IntPtr.Zero)
        {
            return;
        }

        try
        {
            var handle = GCHandle.FromIntPtr(userData);
            if (handle.Target is not RequestAcceptedCallbackState state)
            {
                return;
            }

            state.Report(new RequestAcceptedSummary(
                RequestId: Marshal.PtrToStringUTF8(requestId) ?? string.Empty,
                TaskId: Marshal.PtrToStringUTF8(taskId) ?? string.Empty,
                Method: Marshal.PtrToStringUTF8(method) ?? string.Empty,
                Size: Marshal.PtrToStringUTF8(size) ?? string.Empty,
                ObjectId: Marshal.PtrToStringUTF8(objectId) ?? string.Empty,
                ClientId: Marshal.PtrToStringUTF8(clientId) ?? string.Empty,
                AcceptedTimestampMs: acceptedTimestampMs));
        }
        catch
        {
            // Native callbacks must never throw across the ABI boundary.
        }
    }

    private static ArtifactDownloadResult TryDownloadArtifact(string method, string requestId, RequestArtifact? artifact)
    {
        if (artifact is null)
        {
            return ArtifactDownloadResult.None;
        }
        if (!artifact.Ready)
        {
            return new ArtifactDownloadResult(null, false, "artifact 尚未标记为 ready");
        }
        if (string.IsNullOrWhiteSpace(artifact.TransferHost) || artifact.TransferPort == 0)
        {
            return new ArtifactDownloadResult(null, false, "artifact 缺少可用的传输地址");
        }

        try
        {
            var destinationPath = BuildArtifactDestinationPath(method, requestId, artifact);
            DownloadArtifactToFile(artifact, destinationPath);
            return new ArtifactDownloadResult(destinationPath, true, string.Empty);
        }
        catch (Exception ex)
        {
            return new ArtifactDownloadResult(null, false, ex.Message);
        }
    }

    private static string BuildArtifactDestinationPath(string method, string requestId, RequestArtifact artifact)
    {
        var downloadDirectory = ResolveDownloadDirectory();
        Directory.CreateDirectory(downloadDirectory);

        var suffix = ResolveArtifactSuffix(method, artifact.ContentType);
        var baseName = SanitizeFileComponent($"{method}-{requestId}", "artifact");
        var candidate = Path.Combine(downloadDirectory, $"{baseName}{suffix}");
        if (!File.Exists(candidate))
        {
            return candidate;
        }

        for (var index = 1; index < 10_000; index++)
        {
            candidate = Path.Combine(downloadDirectory, $"{baseName}-{index}{suffix}");
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new IOException("无法在 download 目录里分配唯一的 artifact 文件名。");
    }

    private static string ResolveDownloadDirectory()
    {
        var currentDirectory = Environment.CurrentDirectory;
        if (Directory.Exists(Path.Combine(currentDirectory, "backend"))
            && Directory.Exists(Path.Combine(currentDirectory, "frontend")))
        {
            return Path.Combine(currentDirectory, "download");
        }

        var probe = new DirectoryInfo(AppContext.BaseDirectory);
        while (probe is not null)
        {
            if (Directory.Exists(Path.Combine(probe.FullName, "backend"))
                && Directory.Exists(Path.Combine(probe.FullName, "frontend")))
            {
                return Path.Combine(probe.FullName, "download");
            }

            probe = probe.Parent;
        }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "superweb-client",
            "download");
    }

    private static string ResolveArtifactSuffix(string method, string contentType)
    {
        if ((!string.IsNullOrWhiteSpace(contentType) && contentType.StartsWith("text/", StringComparison.OrdinalIgnoreCase))
            || string.Equals(method, DefaultFreeContentMethod, StringComparison.OrdinalIgnoreCase))
        {
            return ".txt";
        }

        return ".bin";
    }

    private static string SanitizeFileComponent(string value, string fallback)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var builder = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            builder.Append(invalid.Contains(ch) ? '-' : ch);
        }

        var sanitized = builder.ToString().Trim(' ', '.', '-', '_');
        return string.IsNullOrWhiteSpace(sanitized) ? fallback : sanitized;
    }

    private static void DownloadArtifactToFile(RequestArtifact artifact, string destinationPath)
    {
        var requestPayload = Encoding.UTF8.GetBytes(artifact.ArtifactId);
        var tmpPath = $"{destinationPath}.tmp";
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);

        using var client = new TcpClient();
        client.ReceiveTimeout = (int)TimeSpan.FromSeconds(ArtifactTransferTimeoutSeconds).TotalMilliseconds;
        client.SendTimeout = client.ReceiveTimeout;
        client.Connect(artifact.TransferHost, checked((int)artifact.TransferPort));

        using var stream = client.GetStream();
        stream.Write(BuildArtifactRequest(requestPayload));

        var headerPrefix = ReadExactly(stream, 6);
        ValidateHeaderPrefix(headerPrefix);
        var messageType = headerPrefix[5];
        string checksum;
        string contentType;
        ulong declaredSizeBytes;

        if (messageType == 2)
        {
            var initHeader = Combine(headerPrefix, ReadExactly(stream, 20));
            declaredSizeBytes = BinaryPrimitives.ReadUInt64BigEndian(initHeader.AsSpan(6, 8));
            var checksumLength = BinaryPrimitives.ReadUInt32BigEndian(initHeader.AsSpan(14, 4));
            var contentTypeLength = BinaryPrimitives.ReadUInt32BigEndian(initHeader.AsSpan(18, 4));
            var payload = ReadExactly(stream, checked((int)(checksumLength + contentTypeLength)));
            checksum = Encoding.UTF8.GetString(payload, 0, checked((int)checksumLength));
            contentType = Encoding.UTF8.GetString(payload, checked((int)checksumLength), checked((int)contentTypeLength));
        }
        else if (messageType == 5)
        {
            ThrowArtifactServerError(stream, headerPrefix);
            return;
        }
        else
        {
            throw new InvalidDataException("artifact 下载链路收到未知的首帧类型。");
        }

        using var fileStream = File.Create(tmpPath);
        using var sha256 = SHA256.Create();
        ulong bytesWritten = 0;

        while (true)
        {
            headerPrefix = ReadExactly(stream, 6);
            ValidateHeaderPrefix(headerPrefix);
            messageType = headerPrefix[5];

            if (messageType == 3)
            {
                var chunkHeader = Combine(headerPrefix, ReadExactly(stream, 12));
                var length = BinaryPrimitives.ReadUInt32BigEndian(chunkHeader.AsSpan(14, 4));
                var payload = ReadExactly(stream, checked((int)length));
                fileStream.Write(payload);
                sha256.TransformBlock(payload, 0, payload.Length, null, 0);
                bytesWritten += (ulong)payload.Length;
                continue;
            }

            if (messageType == 4)
            {
                var endHeader = Combine(headerPrefix, ReadExactly(stream, 8));
                var finalSize = BinaryPrimitives.ReadUInt64BigEndian(endHeader.AsSpan(6, 8));
                if (finalSize != bytesWritten)
                {
                    throw new InvalidDataException("artifact 结束帧的大小与实际下载字节数不一致。");
                }
                break;
            }

            if (messageType == 5)
            {
                ThrowArtifactServerError(stream, headerPrefix);
                return;
            }

            throw new InvalidDataException("artifact 下载链路收到未知的数据帧类型。");
        }

        sha256.TransformFinalBlock([], 0, 0);
        var digest = Convert.ToHexString(sha256.Hash ?? []).ToLowerInvariant();
        if (!string.Equals(digest, checksum, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("artifact checksum mismatch");
        }
        if (bytesWritten != artifact.SizeBytes || bytesWritten != declaredSizeBytes)
        {
            throw new InvalidDataException("artifact size mismatch");
        }

        if (File.Exists(destinationPath))
        {
            File.Delete(destinationPath);
        }
        File.Move(tmpPath, destinationPath);
    }

    private static byte[] BuildArtifactRequest(byte[] artifactIdBytes)
    {
        var header = new byte[10];
        Encoding.ASCII.GetBytes("SWAD").CopyTo(header, 0);
        header[4] = 1;
        header[5] = 1;
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(6, 4), checked((uint)artifactIdBytes.Length));
        return Combine(header, artifactIdBytes);
    }

    private static void ValidateHeaderPrefix(byte[] headerPrefix)
    {
        if (headerPrefix.Length != 6
            || headerPrefix[0] != (byte)'S'
            || headerPrefix[1] != (byte)'W'
            || headerPrefix[2] != (byte)'A'
            || headerPrefix[3] != (byte)'D'
            || headerPrefix[4] != 1)
        {
            throw new InvalidDataException("artifact 传输协议头无效。");
        }
    }

    private static void ThrowArtifactServerError(NetworkStream stream, byte[] headerPrefix)
    {
        var errorHeader = Combine(headerPrefix, ReadExactly(stream, 4));
        var length = BinaryPrimitives.ReadUInt32BigEndian(errorHeader.AsSpan(6, 4));
        var payload = ReadExactly(stream, checked((int)length));
        throw new InvalidOperationException(Encoding.UTF8.GetString(payload));
    }

    private static byte[] ReadExactly(NetworkStream stream, int size)
    {
        var buffer = new byte[size];
        var offset = 0;
        while (offset < size)
        {
            var read = stream.Read(buffer, offset, size - offset);
            if (read <= 0)
            {
                throw new IOException("artifact 数据面连接在传输过程中被关闭。");
            }
            offset += read;
        }

        return buffer;
    }

    private static byte[] Combine(byte[] first, byte[] second)
    {
        var combined = new byte[first.Length + second.Length];
        Buffer.BlockCopy(first, 0, combined, 0, first.Length);
        Buffer.BlockCopy(second, 0, combined, first.Length, second.Length);
        return combined;
    }

    private static string NormalizeGemvSize(string? size)
    {
        return (size ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "small" => "small",
            "mid" => "mid",
            "medium" => "mid",
            _ => "large",
        };
    }

    private static uint ResolveGemvVectorLength(string? size)
    {
        return NormalizeGemvSize(size) switch
        {
            "small" => SmallVectorLength,
            "mid" => MidVectorLength,
            _ => LargeVectorLength,
        };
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
            size = new byte[32],
            object_id = new byte[128],
            stream_id = new byte[128],
            task_id = new byte[128],
            error_message = new byte[512],
            output_text = new byte[2048],
            result_artifact = new SwcArtifactDescriptor
            {
                artifact_id = new byte[128],
                content_type = new byte[64],
                checksum = new byte[128],
                producer_node_id = new byte[64],
                transfer_host = new byte[256],
            },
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
        uint vector_length,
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
    private static extern int swc_request_gemv(
        IntPtr handle,
        ref SwcRequestOptions options,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string size,
        IntPtr input_values,
        uint value_count,
        ref SwcResponse out_response,
        SwcRequestAcceptedCallback? on_request_accepted,
        IntPtr user_data,
        byte[] error_message,
        uint error_message_capacity);

    [DllImport(BackendDllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int swc_request_conv2d(
        IntPtr handle,
        ref SwcRequestOptions options,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string size,
        ref SwcConv2dShape shape,
        ref SwcResponse out_response,
        SwcRequestAcceptedCallback? on_request_accepted,
        IntPtr user_data,
        byte[] error_message,
        uint error_message_capacity);

    [DllImport(BackendDllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int swc_request_free_content(
        IntPtr handle,
        ref SwcRequestOptions options,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string method,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string content,
        ref SwcResponse out_response,
        SwcRequestAcceptedCallback? on_request_accepted,
        IntPtr user_data,
        byte[] error_message,
        uint error_message_capacity);

    [DllImport(BackendDllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void swc_reset_response(ref SwcResponse response);

    [DllImport(BackendDllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void swc_free_vector(ref SwcVectorBuffer buffer);

    [DllImport(BackendDllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void swc_close_client(IntPtr handle);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void SwcRequestAcceptedCallback(
        IntPtr request_id,
        IntPtr task_id,
        IntPtr method,
        IntPtr size,
        IntPtr object_id,
        IntPtr client_id,
        ulong accepted_timestamp_ms,
        IntPtr user_data);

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
    private struct SwcConv2dShape
    {
        public uint tensor_h;
        public uint tensor_w;
        public uint channels_in;
        public uint channels_out;
        public uint kernel_size;
        public uint padding;
        public uint stride;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SwcVectorBuffer
    {
        public IntPtr values;
        public uint length;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SwcArtifactDescriptor
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 128)]
        public byte[] artifact_id;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)]
        public byte[] content_type;

        public ulong size_bytes;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 128)]
        public byte[] checksum;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)]
        public byte[] producer_node_id;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)]
        public byte[] transfer_host;

        public uint transfer_port;
        public uint chunk_size;
        public byte ready;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SwcResponse
    {
        public int status_code;
        public ulong timestamp_ms;
        public ulong elapsed_ms;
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

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[] size;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 128)]
        public byte[] object_id;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 128)]
        public byte[] stream_id;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 128)]
        public byte[] task_id;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 512)]
        public byte[] error_message;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 2048)]
        public byte[] output_text;

        public SwcArtifactDescriptor result_artifact;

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

    private sealed class RequestAcceptedCallbackState
    {
        private readonly Action<RequestAcceptedSummary> _onAccepted;

        public RequestAcceptedCallbackState(Action<RequestAcceptedSummary> onAccepted)
        {
            _onAccepted = onAccepted;
        }

        public void Report(RequestAcceptedSummary summary)
        {
            _onAccepted(summary);
        }
    }

    private readonly record struct ArtifactDownloadResult(
        string? LocalPath,
        bool Downloaded,
        string ErrorMessage)
    {
        public static ArtifactDownloadResult None => new(null, false, string.Empty);
    }
}

public sealed record ConnectionSummary(
    string Host,
    ushort Port,
    string Source,
    uint WorkerCount,
    uint ClientCount,
    string ClientId);

public sealed record Conv2dRequestShape(
    uint TensorH,
    uint TensorW,
    uint ChannelsIn,
    uint ChannelsOut,
    uint KernelSize,
    uint Padding,
    uint Stride);

public sealed record RequestArtifact(
    string ArtifactId,
    string ContentType,
    ulong SizeBytes,
    string ProducerNodeId,
    string TransferHost,
    uint TransferPort,
    uint ChunkSize,
    bool Ready);

public sealed record RequestSummary(
    string RequestId,
    string Method,
    string Size,
    string ObjectId,
    string StreamId,
    string TaskId,
    int StatusCode,
    string ErrorMessage,
    string OutputText,
    uint OutputLength,
    uint WorkerCount,
    uint ClientCount,
    string ClientId,
    uint IterationCount,
    ulong ElapsedMs,
    IReadOnlyList<float> OutputValues,
    RequestArtifact? ResultArtifact,
    string? LocalArtifactPath,
    bool ArtifactDownloaded,
    string ArtifactDownloadError);

public sealed record RequestAcceptedSummary(
    string RequestId,
    string TaskId,
    string Method,
    string Size,
    string ObjectId,
    string ClientId,
    ulong AcceptedTimestampMs);
