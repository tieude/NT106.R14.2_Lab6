#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Frontend.Api;

public sealed class ClinicApiClient : IDisposable
{
    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ReconnectInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan HeartbeatTimeout = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan DefaultRequestTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan FileTransferTimeout = TimeSpan.FromSeconds(60);

    private readonly Dictionary<string, TaskCompletionSource<MessageEnvelope>> _pendingRequests = new();
    private readonly object _pendingRequestsLock = new();
    private readonly object _sessionLock = new();

    private readonly SemaphoreSlim _pendingOpsLock = new(1, 1);
    private readonly SemaphoreSlim _flushLock = new(1, 1);
    private readonly Dictionary<string, PendingRegisterOp> _pendingOps = new(StringComparer.Ordinal);
    private long _pendingOpSequence;
    private int _pendingOpsCount;

    private string _host = string.Empty;
    private int _port;
    private TcpSession? _activeSession;
    private CancellationTokenSource? _lifecycleCts;
    private Task? _supervisorTask;
    private int _disposed;

    public bool IsConnected
    {
        get
        {
            lock (_sessionLock)
            {
                return _activeSession is { IsReady: true };
            }
        }
    }

    public string ClientId { get; private set; } = string.Empty;

    public string Role { get; private set; } = string.Empty;

    public int PendingOpsCount => Volatile.Read(ref _pendingOpsCount);

    public event Action<bool, string>? ConnectionChanged;
    public event Action<ClinicStateDto>? StateUpdated;
    public event Action<string>? LogAdded;
    public event Action<int>? PendingOpsChanged;

    public static string ComputeSha256Hex(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        byte[] hash = SHA256.HashData(data);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public async Task ConnectAsync(
        string host,
        int port,
        string clientId,
        string role,
        CancellationToken ct = default)
    {
        ThrowIfDisposed();

        if (string.IsNullOrWhiteSpace(host))
        {
            throw new ArgumentException("Host không được để trống.", nameof(host));
        }

        if (port is <= 0 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port), "Port phải trong khoảng 1..65535.");
        }

        if (string.IsNullOrWhiteSpace(clientId))
        {
            throw new ArgumentException("ClientId không được để trống.", nameof(clientId));
        }

        if (string.IsNullOrWhiteSpace(role))
        {
            throw new ArgumentException("Role không được để trống.", nameof(role));
        }

        await StopLifecycleInternalAsync(notifyDisconnected: false).ConfigureAwait(false);

        _host = host.Trim();
        _port = port;
        ClientId = clientId.Trim();
        Role = role.Trim();

        await LoadPendingOpsAsync().ConfigureAwait(false);

        var lifecycleCts = new CancellationTokenSource();
        _lifecycleCts = lifecycleCts;

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, lifecycleCts.Token);

        TcpSession session;
        try
        {
            session = await OpenAndHandshakeSessionAsync(linkedCts.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            lifecycleCts.Cancel();
            lifecycleCts.Dispose();
            _lifecycleCts = null;

            string msg = $"Kết nối {_host}:{_port} thất bại: {ex.Message}";
            SafeRaiseLog($"[ERR] {msg}");
            SafeRaiseConnectionChanged(false, msg);
            throw;
        }

        session.IsReady = true;
        lock (_sessionLock)
        {
            _activeSession = session;
        }

        string connectedMsg = $"Đã kết nối {_host}:{_port} ({ClientId} - {Role})";
        SafeRaiseLog($"[RECV] {connectedMsg}");
        SafeRaiseConnectionChanged(true, connectedMsg);

        _supervisorTask = Task.Run(() => SuperviseConnectionAsync(session, lifecycleCts.Token));

        await FlushPendingOpsAsync().ConfigureAwait(false);
        await GetStateAsync(linkedCts.Token).ConfigureAwait(false);
    }

    public async Task DisconnectAsync()
    {
        await StopLifecycleInternalAsync(notifyDisconnected: true).ConfigureAwait(false);
    }

    public async Task<ApiResult<ClinicStateDto>> GetStateAsync(CancellationToken ct = default)
    {
        ApiResult<ClinicStateDto> result = await SendRequestAsync<ClinicStateDto>(
            type: "GET_STATE",
            payloadObj: new object(),
            opId: null,
            timeout: DefaultRequestTimeout,
            logPrefix: "[SEND]",
            suppressRoutineLog: false,
            ct: ct).ConfigureAwait(false);

        if (result.Ok && result.Data is not null)
        {
            SafeRaiseStateUpdated(result.Data);
        }

        return result;
    }

    public async Task<ApiResult<RegisterResponseDto>> RegisterPatientAsync(
        RegisterRequestDto req,
        string opId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);

        string effectiveOpId = string.IsNullOrWhiteSpace(opId)
            ? Guid.NewGuid().ToString("N")
            : opId.Trim();

        ApiResult<RegisterResponseDto> result = await SendRequestAsync<RegisterResponseDto>(
            type: "REGISTER_PATIENT",
            payloadObj: req,
            opId: effectiveOpId,
            timeout: DefaultRequestTimeout,
            logPrefix: "[SEND]",
            suppressRoutineLog: false,
            ct: ct).ConfigureAwait(false);

        if (result.NetworkFailed)
        {
            await SavePendingOpAsync(effectiveOpId, req).ConfigureAwait(false);
        }
        else if (result.Ok)
        {
            await RemovePendingOpAsync(effectiveOpId).ConfigureAwait(false);
        }

        return result;
    }

    public async Task FlushPendingOpsAsync()
    {
        if (Volatile.Read(ref _disposed) != 0 || !IsConnected)
        {
            return;
        }

        CancellationToken lifecycleToken = _lifecycleCts?.Token ?? CancellationToken.None;
        try
        {
            await _flushLock.WaitAsync(lifecycleToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex)
        {
            SafeRaiseLog($"[ERR] Hủy đẩy hàng đợi bù: {ex.Message}");
            return;
        }

        try
        {
            List<PendingRegisterOp> snapshot = await GetPendingOpsSnapshotAsync().ConfigureAwait(false);
            if (snapshot.Count == 0)
            {
                return;
            }

            SafeRaiseLog($"[SEND] Bắt đầu đẩy bù {snapshot.Count} lệnh đăng ký tồn đọng (pending_ops_{SanitizeFileName(ClientId)}.json).");

            foreach (PendingRegisterOp item in snapshot)
            {
                if (lifecycleToken.IsCancellationRequested || !IsConnected)
                {
                    break;
                }

                ApiResult<RegisterResponseDto> res = await RegisterPatientAsync(
                    item.Request,
                    item.OpId,
                    lifecycleToken).ConfigureAwait(false);

                if (res.NetworkFailed)
                {
                    SafeRaiseLog($"[ERR] Đẩy bù opId={item.OpId} gián đoạn do mạng, giữ lại để thử lần sau.");
                    break;
                }

                if (!res.Ok)
                {
                    SafeRaiseLog($"[ERR] Đẩy bù opId={item.OpId} bị từ chối: [{res.ErrorCode}] {res.Error}");
                }
            }
        }
        finally
        {
            _flushLock.Release();
        }
    }

    public Task<ApiResult<VisitDto>> CallNextAsync(string room, CancellationToken ct = default)
    {
        return SendRequestAsync<VisitDto>(
            type: "CALL_NEXT",
            payloadObj: new { room },
            opId: null,
            timeout: DefaultRequestTimeout,
            logPrefix: "[SEND]",
            suppressRoutineLog: false,
            ct: ct);
    }

    public Task<ApiResult<VisitDto>> OrderServiceAsync(
        int luotKhamId,
        string service,
        CancellationToken ct = default)
    {
        return SendRequestAsync<VisitDto>(
            type: "ORDER_SERVICE",
            payloadObj: new { luotKhamId, service },
            opId: null,
            timeout: DefaultRequestTimeout,
            logPrefix: "[SEND]",
            suppressRoutineLog: false,
            ct: ct);
    }

    public async Task<ApiResult<UploadResultResponseDto>> UploadResultAsync(
        UploadResultRequestDto req,
        string opId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);

        string effectiveOpId = string.IsNullOrWhiteSpace(opId)
            ? Guid.NewGuid().ToString("N")
            : opId.Trim();

        int base64Len = req.ContentBase64?.Length ?? 0;
        SafeRaiseLog(
            $"[UPLOAD] Gửi kết quả luotKhamId={req.LuotKhamId} type={req.ResultType} file={req.FileName ?? "(none)"} base64Chars={base64Len}");

        ApiResult<UploadResultResponseDto> result = await SendRequestAsync<UploadResultResponseDto>(
            type: "UPLOAD_RESULT",
            payloadObj: req,
            opId: effectiveOpId,
            timeout: FileTransferTimeout,
            logPrefix: "[UPLOAD]",
            suppressRoutineLog: false,
            ct: ct).ConfigureAwait(false);

        if (result.Ok && result.Data is not null)
        {
            SafeRaiseLog(
                $"[UPLOAD] Thành công ketQuaId={result.Data.KetQuaId} size={result.Data.FileSize} sha256={result.Data.Sha256}");
        }

        return result;
    }

    public Task<ApiResult<VisitDto>> CreatePrescriptionAsync(
        CreatePrescriptionRequestDto req,
        string opId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(req);

        string effectiveOpId = string.IsNullOrWhiteSpace(opId)
            ? Guid.NewGuid().ToString("N")
            : opId.Trim();

        return SendRequestAsync<VisitDto>(
            type: "CREATE_PRESCRIPTION",
            payloadObj: req,
            opId: effectiveOpId,
            timeout: DefaultRequestTimeout,
            logPrefix: "[SEND]",
            suppressRoutineLog: false,
            ct: ct);
    }

    public Task<ApiResult<VisitDto>> DispenseMedicineAsync(
        int luotKhamId,
        string opId,
        CancellationToken ct = default)
    {
        string effectiveOpId = string.IsNullOrWhiteSpace(opId)
            ? Guid.NewGuid().ToString("N")
            : opId.Trim();

        return SendRequestAsync<VisitDto>(
            type: "DISPENSE_MEDICINE",
            payloadObj: new { luotKhamId },
            opId: effectiveOpId,
            timeout: DefaultRequestTimeout,
            logPrefix: "[SEND]",
            suppressRoutineLog: false,
            ct: ct);
    }

    public Task<ApiResult<PatientHistoryDto>> GetPatientHistoryAsync(
        int? benhNhanId,
        string? maBenhNhan,
        CancellationToken ct = default)
    {
        return SendRequestAsync<PatientHistoryDto>(
            type: "GET_PATIENT_HISTORY",
            payloadObj: new { benhNhanId, maBenhNhan },
            opId: null,
            timeout: DefaultRequestTimeout,
            logPrefix: "[SEND]",
            suppressRoutineLog: false,
            ct: ct);
    }

    public Task<ApiResult<ResultFileDto>> GetResultFileAsync(int ketQuaId, CancellationToken ct = default)
    {
        return SendRequestAsync<ResultFileDto>(
            type: "GET_RESULT_FILE",
            payloadObj: new { ketQuaId },
            opId: null,
            timeout: FileTransferTimeout,
            logPrefix: "[SEND]",
            suppressRoutineLog: false,
            ct: ct);
    }

    public Task<ApiResult<SummaryDto>> GetSummaryAsync(CancellationToken ct = default)
    {
        return SendRequestAsync<SummaryDto>(
            type: "GET_SUMMARY",
            payloadObj: new object(),
            opId: null,
            timeout: DefaultRequestTimeout,
            logPrefix: "[SEND]",
            suppressRoutineLog: false,
            ct: ct);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        CancellationTokenSource? cts = Interlocked.Exchange(ref _lifecycleCts, null);
        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException ex)
            {
                SafeRaiseLog($"[ERR] CTS đã giải phóng khi Dispose: {ex.Message}");
            }
            cts.Dispose();
        }

        TcpSession? session;
        lock (_sessionLock)
        {
            session = _activeSession;
            _activeSession = null;
        }

        session?.Dispose();
        FailAllPendingRequests(new ObjectDisposedException(nameof(ClinicApiClient)));
    }

    private async Task StopLifecycleInternalAsync(bool notifyDisconnected)
    {
        CancellationTokenSource? cts = Interlocked.Exchange(ref _lifecycleCts, null);
        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException ex)
            {
                SafeRaiseLog($"[ERR] CTS đã giải phóng khi ngắt kết nối: {ex.Message}");
            }
        }

        TcpSession? session;
        lock (_sessionLock)
        {
            session = _activeSession;
            _activeSession = null;
        }

        bool wasConnected = session is { IsReady: true };
        session?.Dispose();
        FailAllPendingRequests(new IOException("Client đã chủ động ngắt kết nối."));

        Task? supervisor = Interlocked.Exchange(ref _supervisorTask, null);
        if (supervisor is not null)
        {
            try
            {
                await supervisor.ConfigureAwait(false);
            }
            catch (OperationCanceledException ex)
            {
                SafeRaiseLog($"[ERR] Dừng luồng giám sát kết nối: {ex.Message}");
            }
            catch (Exception ex)
            {
                SafeRaiseLog($"[ERR] Lỗi khi dừng luồng giám sát kết nối: {ex.Message}");
            }
        }

        cts?.Dispose();

        if (notifyDisconnected && (wasConnected || session is not null))
        {
            SafeRaiseLog("[RECV] Đã ngắt kết nối khỏi server.");
            SafeRaiseConnectionChanged(false, "Đã ngắt kết nối.");
        }
    }

    private async Task<TcpSession> OpenAndHandshakeSessionAsync(CancellationToken ct)
    {
        var tcpClient = new TcpClient
        {
            NoDelay = true
        };

        TcpSession? session = null;
        try
        {
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            connectCts.CancelAfter(ConnectTimeout);

            await tcpClient.ConnectAsync(_host, _port, connectCts.Token).ConfigureAwait(false);
            tcpClient.NoDelay = true;

            NetworkStream stream = tcpClient.GetStream();
            session = new TcpSession(tcpClient, stream);
            session.ReadLoopTask = Task.Run(() => ReadLoopAsync(session));

            ApiResult<JsonElement> helloRes = await SendOnSessionAsync<JsonElement>(
                session: session,
                type: "HELLO",
                payloadObj: new { clientId = ClientId, role = Role },
                opId: null,
                timeout: DefaultRequestTimeout,
                logPrefix: "[SEND]",
                suppressRoutineLog: false,
                ct: ct).ConfigureAwait(false);

            if (!helloRes.Ok)
            {
                throw new InvalidOperationException(
                    $"Handshake HELLO thất bại: [{helloRes.ErrorCode}] {helloRes.Error}");
            }

            return session;
        }
        catch (Exception)
        {
            if (session is not null)
            {
                session.Dispose();
            }
            else
            {
                tcpClient.Dispose();
            }

            throw;
        }
    }

    private async Task SuperviseConnectionAsync(TcpSession initialSession, CancellationToken lifecycleCt)
    {
        TcpSession? currentSession = initialSession;

        while (!lifecycleCt.IsCancellationRequested)
        {
            if (currentSession is not null)
            {
                Task readTask = currentSession.ReadLoopTask ?? Task.CompletedTask;

                while (!readTask.IsCompleted && !lifecycleCt.IsCancellationRequested)
                {
                    Task delayTask = Task.Delay(HeartbeatInterval, lifecycleCt);
                    Task finished;
                    try
                    {
                        finished = await Task.WhenAny(readTask, delayTask).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException ex)
                    {
                        SafeRaiseLog($"[ERR] Hủy chu kỳ heartbeat: {ex.Message}");
                        return;
                    }

                    if (finished == readTask || lifecycleCt.IsCancellationRequested)
                    {
                        break;
                    }

                    ApiResult<JsonElement> pingRes = await SendOnSessionAsync<JsonElement>(
                        session: currentSession,
                        type: "PING",
                        payloadObj: new object(),
                        opId: null,
                        timeout: HeartbeatTimeout,
                        logPrefix: "[SEND]",
                        suppressRoutineLog: true,
                        ct: lifecycleCt).ConfigureAwait(false);

                    if (pingRes.NetworkFailed && !lifecycleCt.IsCancellationRequested)
                    {
                        SafeRaiseLog($"[ERR] Heartbeat PING thất bại ({pingRes.ErrorCode}): {pingRes.Error}");
                        currentSession.Dispose();
                        break;
                    }
                }

                try
                {
                    await readTask.ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    SafeRaiseLog($"[ERR] Luồng đọc kết thúc với lỗi: {ex.Message}");
                }

                ClearSessionIfCurrent(currentSession);
                currentSession.Dispose();
                currentSession = null;

                if (lifecycleCt.IsCancellationRequested)
                {
                    break;
                }

                string lostMsg = $"Mất kết nối {_host}:{_port}. Đang tự kết nối lại mỗi 2s...";
                SafeRaiseLog($"[ERR] {lostMsg}");
                SafeRaiseConnectionChanged(false, lostMsg);
            }

            while (!lifecycleCt.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(ReconnectInterval, lifecycleCt).ConfigureAwait(false);
                }
                catch (OperationCanceledException ex)
                {
                    SafeRaiseLog($"[ERR] Dừng chu kỳ auto-reconnect: {ex.Message}");
                    return;
                }

                try
                {
                    TcpSession reconnectedSession = await OpenAndHandshakeSessionAsync(lifecycleCt)
                        .ConfigureAwait(false);

                    reconnectedSession.IsReady = true;
                    lock (_sessionLock)
                    {
                        _activeSession = reconnectedSession;
                    }

                    currentSession = reconnectedSession;

                    string reconnectedMsg = $"Đã kết nối lại {_host}:{_port} ({ClientId} - {Role})";
                    SafeRaiseLog($"[RECV] {reconnectedMsg}");
                    SafeRaiseConnectionChanged(true, reconnectedMsg);

                    await FlushPendingOpsAsync().ConfigureAwait(false);
                    await GetStateAsync(lifecycleCt).ConfigureAwait(false);
                    break;
                }
                catch (OperationCanceledException ex)
                {
                    SafeRaiseLog($"[ERR] Hủy kết nối lại: {ex.Message}");
                    return;
                }
                catch (Exception ex)
                {
                    SafeRaiseLog($"[ERR] Kết nối lại {_host}:{_port} thất bại: {ex.Message}");
                }
            }
        }
    }

    private async Task ReadLoopAsync(TcpSession session)
    {
        try
        {
            while (!session.Cts.Token.IsCancellationRequested)
            {
                MessageEnvelope? envelope = await TcpCodec
                    .ReadJsonFrameAsync(session.Stream, session.Cts.Token)
                    .ConfigureAwait(false);

                if (envelope is null)
                {
                    if (!session.Cts.Token.IsCancellationRequested)
                    {
                        SafeRaiseLog("[ERR] Server đã đóng luồng TCP.");
                    }
                    break;
                }

                if (string.Equals(envelope.Type, "STATE_UPDATED", StringComparison.OrdinalIgnoreCase))
                {
                    ClinicStateDto? state = TcpCodec.DeserializePayload<ClinicStateDto>(envelope.Payload);
                    if (state is not null)
                    {
                        SafeRaiseLog(
                            $"[RECV] STATE_UPDATED cycleIdx={state.CycleIdx} p1={state.P1Queue.Count} active={state.ActivePatients.Count} all={state.AllVisits.Count}");
                        SafeRaiseStateUpdated(state);
                    }
                    continue;
                }

                TaskCompletionSource<MessageEnvelope>? tcs = null;
                if (!string.IsNullOrEmpty(envelope.ReqId))
                {
                    lock (_pendingRequestsLock)
                    {
                        if (_pendingRequests.TryGetValue(envelope.ReqId, out tcs))
                        {
                            _pendingRequests.Remove(envelope.ReqId);
                        }
                    }
                }

                if (tcs is not null)
                {
                    tcs.TrySetResult(envelope);
                }
                else if (!string.Equals(envelope.Type, "PONG", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(envelope.Type, "PING_RES", StringComparison.OrdinalIgnoreCase))
                {
                    SafeRaiseLog($"[RECV] Bỏ qua gói tin không khớp reqId: type={envelope.Type} reqId={envelope.ReqId}");
                }
            }
        }
        catch (OperationCanceledException ex)
        {
            if (!session.Cts.Token.IsCancellationRequested)
            {
                SafeRaiseLog($"[ERR] Luồng đọc bị hủy ngoài ý muốn: {ex.Message}");
            }
        }
        catch (Exception ex)
        {
            if (!session.Cts.Token.IsCancellationRequested)
            {
                SafeRaiseLog($"[ERR] Lỗi luồng đọc TCP: {ex.Message}");
            }
        }
        finally
        {
            bool wasActive = ClearSessionIfCurrent(session);
            session.Dispose();

            if (wasActive || !session.IsReady)
            {
                FailAllPendingRequests(
                    new IOException("Mất kết nối TCP tới server trước khi nhận phản hồi."));
            }
        }
    }

    private Task<ApiResult<T>> SendRequestAsync<T>(
        string type,
        object? payloadObj,
        string? opId,
        TimeSpan timeout,
        string logPrefix,
        bool suppressRoutineLog,
        CancellationToken ct)
    {
        TcpSession? session;
        lock (_sessionLock)
        {
            session = _activeSession;
        }

        if (session is null || !session.IsReady)
        {
            string msg = $"Chưa kết nối tới server khi gọi {type}.";
            SafeRaiseLog($"[ERR] {msg}");
            return Task.FromResult(new ApiResult<T>
            {
                Ok = false,
                ErrorCode = "DISCONNECTED",
                Error = msg,
                NetworkFailed = true
            });
        }

        return SendOnSessionAsync<T>(session, type, payloadObj, opId, timeout, logPrefix, suppressRoutineLog, ct);
    }

    private async Task<ApiResult<T>> SendOnSessionAsync<T>(
        TcpSession session,
        string type,
        object? payloadObj,
        string? opId,
        TimeSpan timeout,
        string logPrefix,
        bool suppressRoutineLog,
        CancellationToken ct)
    {
        //Tạo đăng ký và chờ phản hồi
        string reqId = Guid.NewGuid().ToString("N");
        var envelope = new MessageEnvelope
        {
            Type = type,
            ReqId = reqId,
            OpId = opId,
            ClientId = ClientId,
            TimestampUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Ok = true,
            ErrorCode = null,
            Error = null,
            Payload = TcpCodec.SerializeToElement(payloadObj ?? new object())
        };

        var tcs = new TaskCompletionSource<MessageEnvelope>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_pendingRequestsLock)
        {
            _pendingRequests[reqId] = tcs;
        }

        try
        {
            if (!suppressRoutineLog)
            {
                string opPart = string.IsNullOrEmpty(opId) ? string.Empty : $" opId={opId}";
                SafeRaiseLog($"{logPrefix} {type} reqId={reqId[..8]}{opPart}");
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct, session.Cts.Token);
            timeoutCts.CancelAfter(timeout);

            await TcpCodec
                .WriteJsonFrameAsync(session.Stream, envelope, session.WriteLock, timeoutCts.Token)
                .ConfigureAwait(false);

            MessageEnvelope response = await tcs.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);

            if (!response.Ok)
            {
                string errCode = response.ErrorCode ?? "SERVER_ERROR";
                string errMsg = response.Error ?? $"Server từ chối lệnh {type}.";
                SafeRaiseLog($"[ERR] {type} thất bại: [{errCode}] {errMsg}");
                return new ApiResult<T>
                {
                    Ok = false,
                    ErrorCode = errCode,
                    Error = errMsg,
                    NetworkFailed = false
                };
            }

            T? data = TcpCodec.DeserializePayload<T>(response.Payload);
            if (!suppressRoutineLog)
            {
                SafeRaiseLog($"[RECV] {response.Type} ok=True reqId={reqId[..8]}");
            }

            return new ApiResult<T>
            {
                Ok = true,
                Data = data,
                NetworkFailed = false
            };
        }
        catch (OperationCanceledException ex)
        {
            string code = ct.IsCancellationRequested ? "CANCELLED" : "TIMEOUT";
            string msg = ct.IsCancellationRequested
                ? $"Lệnh {type} đã bị hủy trước khi nhận ACK: {ex.Message}"
                : $"Quá thời gian chờ phản hồi lệnh {type} ({timeout.TotalSeconds:0}s).";
            SafeRaiseLog($"[ERR] {msg}");
            return new ApiResult<T>
            {
                Ok = false,
                ErrorCode = code,
                Error = msg,
                NetworkFailed = true
            };
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
        {
            string msg = $"Lỗi mạng khi xử lý {type}: {ex.Message}";
            SafeRaiseLog($"[ERR] {msg}");
            return new ApiResult<T>
            {
                Ok = false,
                ErrorCode = "NETWORK_ERROR",
                Error = msg,
                NetworkFailed = true
            };
        }
        catch (Exception ex)
        {
            string msg = $"Lỗi giải mã/xử lý phản hồi {type}: {ex.Message}";
            SafeRaiseLog($"[ERR] {msg}");
            return new ApiResult<T>
            {
                Ok = false,
                ErrorCode = "CLIENT_ERROR",
                Error = msg,
                NetworkFailed = false
            };
        }
        finally
        {
            lock (_pendingRequestsLock)
            {
                _pendingRequests.Remove(reqId);
            }
        }
    }

    private bool ClearSessionIfCurrent(TcpSession session)
    {
        session.IsReady = false;
        lock (_sessionLock)
        {
            if (ReferenceEquals(_activeSession, session))
            {
                _activeSession = null;
                return true;
            }
        }

        return false;
    }

    private void FailAllPendingRequests(Exception ex)
    {
        List<TaskCompletionSource<MessageEnvelope>> toFail;
        lock (_pendingRequestsLock)
        {
            if (_pendingRequests.Count == 0)
            {
                return;
            }

            toFail = new List<TaskCompletionSource<MessageEnvelope>>(_pendingRequests.Values);
            _pendingRequests.Clear();
        }

        foreach (TaskCompletionSource<MessageEnvelope> tcs in toFail)
        {
            tcs.TrySetException(ex);
        }
    }

    private string GetPendingOpsFilePath()
    {
        string safeClientId = SanitizeFileName(string.IsNullOrWhiteSpace(ClientId) ? "default" : ClientId);
        return Path.Combine(Directory.GetCurrentDirectory(), $"pending_ops_{safeClientId}.json");
    }

    private static string SanitizeFileName(string raw)
    {
        char[] invalidChars = Path.GetInvalidFileNameChars();
        char[] buffer = raw.ToCharArray();
        for (int i = 0; i < buffer.Length; i++)
        {
            if (Array.IndexOf(invalidChars, buffer[i]) >= 0)
            {
                buffer[i] = '_';
            }
        }

        return new string(buffer);
    }

    private async Task LoadPendingOpsAsync()
    {
        int count;
        await _pendingOpsLock.WaitAsync().ConfigureAwait(false);
        try
        {
            _pendingOps.Clear();
            string path = GetPendingOpsFilePath();
            if (File.Exists(path))
            {
                try
                {
                    string json = await File.ReadAllTextAsync(path).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(json))
                    {
                        Dictionary<string, PendingRegisterOp>? loaded =
                            JsonSerializer.Deserialize<Dictionary<string, PendingRegisterOp>>(json, TcpCodec.JsonOptions);

                        if (loaded is not null)
                        {
                            long maxOrder = 0;
                            foreach (KeyValuePair<string, PendingRegisterOp> kv in loaded)
                            {
                                if (string.IsNullOrWhiteSpace(kv.Key) || kv.Value?.Request is null)
                                {
                                    continue;
                                }

                                kv.Value.OpId = kv.Key;
                                _pendingOps[kv.Key] = kv.Value;
                                if (kv.Value.Order > maxOrder)
                                {
                                    maxOrder = kv.Value.Order;
                                }
                            }

                            _pendingOpSequence = maxOrder;
                        }
                    }
                }
                catch (Exception ex)
                {
                    SafeRaiseLog($"[ERR] Không thể đọc tệp hàng đợi {Path.GetFileName(path)}: {ex.Message}");
                }
            }

            count = _pendingOps.Count;
            Volatile.Write(ref _pendingOpsCount, count);
        }
        finally
        {
            _pendingOpsLock.Release();
        }

        SafeRaisePendingOpsChanged(count);
    }

    private async Task SavePendingOpAsync(string opId, RegisterRequestDto req)
    {
        int count;
        bool isNew;
        string fileName;

        await _pendingOpsLock.WaitAsync().ConfigureAwait(false);
        try
        {
            isNew = !_pendingOps.ContainsKey(opId);
            if (isNew)
            {
                _pendingOps[opId] = new PendingRegisterOp
                {
                    OpId = opId,
                    Request = CloneRegisterRequest(req),
                    CreatedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    Order = Interlocked.Increment(ref _pendingOpSequence)
                };
            }
            else
            {
                _pendingOps[opId].Request = CloneRegisterRequest(req);
            }

            string path = GetPendingOpsFilePath();
            fileName = Path.GetFileName(path);
            await PersistPendingOpsUnlockedAsync(path).ConfigureAwait(false);

            count = _pendingOps.Count;
            Volatile.Write(ref _pendingOpsCount, count);
        }
        finally
        {
            _pendingOpsLock.Release();
        }

        SafeRaiseLog(
            isNew
                ? $"[ERR] Đã lưu opId={opId} vào {fileName} (tồn đọng: {count})."
                : $"[ERR] Giữ nguyên opId={opId} đã có trong {fileName} (không nhân đôi, tồn đọng: {count}).");
        SafeRaisePendingOpsChanged(count);
    }

    private async Task RemovePendingOpAsync(string opId)
    {
        int count;
        bool removed;

        await _pendingOpsLock.WaitAsync().ConfigureAwait(false);
        try
        {
            removed = _pendingOps.Remove(opId);
            if (removed)
            {
                string path = GetPendingOpsFilePath();
                await PersistPendingOpsUnlockedAsync(path).ConfigureAwait(false);
            }

            count = _pendingOps.Count;
            Volatile.Write(ref _pendingOpsCount, count);
        }
        finally
        {
            _pendingOpsLock.Release();
        }

        if (removed)
        {
            SafeRaiseLog($"[RECV] Đã xóa opId={opId} khỏi hàng đợi tồn đọng (còn lại: {count}).");
            SafeRaisePendingOpsChanged(count);
        }
    }

    private async Task<List<PendingRegisterOp>> GetPendingOpsSnapshotAsync()
    {
        await _pendingOpsLock.WaitAsync().ConfigureAwait(false);
        try
        {
            return _pendingOps.Values
                .OrderBy(op => op.CreatedAtUnixMs)
                .ThenBy(op => op.Order)
                .Select(op => new PendingRegisterOp
                {
                    OpId = op.OpId,
                    Request = CloneRegisterRequest(op.Request),
                    CreatedAtUnixMs = op.CreatedAtUnixMs,
                    Order = op.Order
                })
                .ToList();
        }
        finally
        {
            _pendingOpsLock.Release();
        }
    }

    private async Task PersistPendingOpsUnlockedAsync(string path)
    {
        try
        {
            string json = JsonSerializer.Serialize(_pendingOps, TcpCodec.IndentedJsonOptions);
            await File.WriteAllTextAsync(path, json).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            SafeRaiseLog($"[ERR] Ghi tệp hàng đợi {Path.GetFileName(path)} thất bại: {ex.Message}");
        }
    }

    private static RegisterRequestDto CloneRegisterRequest(RegisterRequestDto src)
    {
        return new RegisterRequestDto
        {
            MaBenhNhan = src.MaBenhNhan,
            HoTen = src.HoTen,
            SoDienThoai = src.SoDienThoai,
            NamSinh = src.NamSinh,
            CoLichHen = src.CoLichHen
        };
    }

    private void ThrowIfDisposed()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            throw new ObjectDisposedException(nameof(ClinicApiClient));
        }
    }

    private void SafeRaiseConnectionChanged(bool connected, string message)
    {
        Action<bool, string>? handler = ConnectionChanged;
        if (handler is null)
        {
            return;
        }

        try
        {
            handler(connected, message);
        }
        catch (Exception ex)
        {
            SafeRaiseLog($"[ERR] Lỗi callback ConnectionChanged: {ex.Message}");
        }
    }

    private void SafeRaiseStateUpdated(ClinicStateDto state)
    {
        Action<ClinicStateDto>? handler = StateUpdated;
        if (handler is null)
        {
            return;
        }

        try
        {
            handler(state);
        }
        catch (Exception ex)
        {
            SafeRaiseLog($"[ERR] Lỗi callback StateUpdated: {ex.Message}");
        }
    }

    private void SafeRaisePendingOpsChanged(int count)
    {
        Action<int>? handler = PendingOpsChanged;
        if (handler is null)
        {
            return;
        }

        try
        {
            handler(count);
        }
        catch (Exception ex)
        {
            SafeRaiseLog($"[ERR] Lỗi callback PendingOpsChanged: {ex.Message}");
        }
    }

    private void SafeRaiseLog(string message)
    {
        Action<string>? handler = LogAdded;
        if (handler is null)
        {
            return;
        }

        try
        {
            handler(message);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ERR] LogAdded handler threw: {ex.Message}");
        }
    }

    private sealed class PendingRegisterOp
    {
        public string OpId { get; set; } = string.Empty;
        public RegisterRequestDto Request { get; set; } = new();
        public long CreatedAtUnixMs { get; set; }
        public long Order { get; set; }
    }

    private sealed class TcpSession : IDisposable
    {
        private int _disposed;

        public TcpSession(TcpClient client, NetworkStream stream)
        {
            Client = client;
            Stream = stream;
        }

        public TcpClient Client { get; }
        public NetworkStream Stream { get; }
        public SemaphoreSlim WriteLock { get; } = new(1, 1);
        public CancellationTokenSource Cts { get; } = new();
        public Task? ReadLoopTask { get; set; }
        public volatile bool IsReady;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            IsReady = false;

            try
            {
                Cts.Cancel();
            }
            catch (ObjectDisposedException ex)
            {
                System.Diagnostics.Debug.WriteLine($"[ERR] Session CTS disposed: {ex.Message}");
            }

            try
            {
                Stream.Dispose();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[ERR] Stream dispose: {ex.Message}");
            }

            try
            {
                Client.Dispose();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[ERR] TcpClient dispose: {ex.Message}");
            }

            Cts.Dispose();
        }
    }
}
