using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace ResticDesktop.Core.Ipc;

public interface IIpcClient
{
    Task<IpcResponseEnvelope> SendCommandAsync(string command, object? payload = null, string? idempotencyKey = null, CancellationToken ct = default);
}

public class NamedPipeIpcClient : IIpcClient
{
    private readonly string _pipeName;

    public NamedPipeIpcClient() : this("local-installation-01")
    {
    }

    public NamedPipeIpcClient(string installationId)
    {
        _pipeName = $"ResticDesktop-IPC-{installationId}";
    }

    public async Task<IpcResponseEnvelope> SendCommandAsync(string command, object? payload = null, string? idempotencyKey = null, CancellationToken ct = default)
    {
        using var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);

        try
        {
            await pipe.ConnectAsync(3000, ct);
        }
        catch (TimeoutException)
        {
            return new IpcResponseEnvelope(
                RequestId: Guid.NewGuid().ToString("N"),
                Accepted: false,
                OperationId: null,
                ErrorCode: "WORKER_DISCONNECTED",
                Message: "Worker service is not responding (offline or Windows Service is not running).",
                DetailsJson: null
            );
        }

        var payloadJson = payload != null ? JsonSerializer.Serialize(payload) : "{}";
        var request = new IpcRequestEnvelope(
            ProtocolVersion: IpcCommands.CurrentProtocolVersion,
            RequestId: Guid.NewGuid().ToString("N"),
            ClientInstanceId: Guid.NewGuid().ToString("N"),
            IdempotencyKey: idempotencyKey ?? Guid.NewGuid().ToString("N"),
            Command: command,
            PayloadJson: payloadJson
        );

        var reqJson = JsonSerializer.Serialize(request);
        var reqBytes = Encoding.UTF8.GetBytes(reqJson + "\n");
        await pipe.WriteAsync(reqBytes, ct);
        await pipe.FlushAsync(ct);

        using var reader = new StreamReader(pipe, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        var resLine = await reader.ReadLineAsync(ct);

        if (string.IsNullOrWhiteSpace(resLine))
        {
            return new IpcResponseEnvelope(
                RequestId: request.RequestId,
                Accepted: false,
                OperationId: null,
                ErrorCode: "EMPTY_RESPONSE",
                Message: "Worker service closed the connection without sending a response.",
                DetailsJson: null
            );
        }

        return JsonSerializer.Deserialize<IpcResponseEnvelope>(resLine)
               ?? throw new FormatException("Invalid IPC response format.");
    }
}
