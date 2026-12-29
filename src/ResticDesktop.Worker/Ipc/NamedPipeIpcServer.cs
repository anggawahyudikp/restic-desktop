using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using ResticDesktop.Core.Ipc;

namespace ResticDesktop.Worker.Ipc;

public class NamedPipeIpcServer
{
    public static readonly AsyncLocal<string?> CurrentAuthenticatedClientSid = new();

    private static readonly HashSet<string> PreEnrollmentAllowedCommands = new(StringComparer.Ordinal)
    {
        IpcCommands.Ping,
        IpcCommands.GetOverview,
        IpcCommands.EnrollOwner
    };

    private readonly string _pipeName;
    private readonly Func<IpcRequestEnvelope, Task<IpcResponseEnvelope>> _commandHandler;
    private readonly SemaphoreSlim _enrollmentLock = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private Task? _listenerTask;

    public string OwnerSid { get; set; }
    public Func<string, Task>? OnOwnerEnrolled { get; set; }

    public NamedPipeIpcServer(string installationId, string ownerSid, Func<IpcRequestEnvelope, Task<IpcResponseEnvelope>> commandHandler)
    {
        _pipeName = $"ResticDesktop-IPC-{installationId}";
        OwnerSid = ownerSid;
        _commandHandler = commandHandler;
    }

    public void Start()
    {
        // Create the first pipe before signaling that the worker is ready.
        _listenerTask = ListenLoopAsync(CreateServerStream());
    }

    public void Stop()
    {
        _cts.Cancel();
        try { _listenerTask?.Wait(2000); } catch { }
        _enrollmentLock.Dispose();
    }

    private PipeSecurity BuildPipeSecurity()
    {
        var pipeSecurity = new PipeSecurity();
        var systemIdentifier = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var adminIdentifier = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);

        pipeSecurity.AddAccessRule(new PipeAccessRule(systemIdentifier, PipeAccessRights.FullControl, AccessControlType.Allow));
        pipeSecurity.AddAccessRule(new PipeAccessRule(adminIdentifier, PipeAccessRights.ReadWrite, AccessControlType.Allow));

        try
        {
            var hostUser = WindowsIdentity.GetCurrent().User;
            if (hostUser != null && !hostUser.Equals(systemIdentifier))
            {
                pipeSecurity.AddAccessRule(new PipeAccessRule(hostUser, PipeAccessRights.FullControl, AccessControlType.Allow));
            }
        }
        catch { }

        var currentOwner = OwnerSid;
        bool isOwnerBound = !string.IsNullOrEmpty(currentOwner) &&
                            !currentOwner.Equals("S-1-5-18", StringComparison.OrdinalIgnoreCase);

        if (isOwnerBound)
        {
            try
            {
                var ownerIdentifier = new SecurityIdentifier(currentOwner);
                pipeSecurity.AddAccessRule(new PipeAccessRule(ownerIdentifier, PipeAccessRights.ReadWrite, AccessControlType.Allow));
            }
            catch { }
        }
        else
        {
            // Saat OwnerSid belum terikat, hanya izinkan pengguna konsol interaktif lokal (R4-03)
            var interactiveIdentifier = new SecurityIdentifier(WellKnownSidType.InteractiveSid, null);
            pipeSecurity.AddAccessRule(new PipeAccessRule(interactiveIdentifier, PipeAccessRights.ReadWrite, AccessControlType.Allow));
        }

        return pipeSecurity;
    }

    private NamedPipeServerStream CreateServerStream() => NamedPipeServerStreamAcl.Create(
        _pipeName,
        PipeDirection.InOut,
        NamedPipeServerStream.MaxAllowedServerInstances,
        PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous,
        inBufferSize: 65536,
        outBufferSize: 65536,
        BuildPipeSecurity());

    private async Task ListenLoopAsync(NamedPipeServerStream firstStream)
    {
        NamedPipeServerStream? serverStream = firstStream;
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    serverStream ??= CreateServerStream();
                    await serverStream.WaitForConnectionAsync(_cts.Token);

                    var acceptedStream = serverStream;
                    serverStream = null;
                    _ = Task.Run(() => ProcessClientConnectionAsync(acceptedStream), CancellationToken.None);
                }
                catch (IOException) when (!_cts.IsCancellationRequested)
                {
                    serverStream?.Dispose();
                    serverStream = null;
                    await Task.Delay(100, _cts.Token);
                }
            }
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested)
        {
        }
        finally
        {
            serverStream?.Dispose();
        }
    }

    private async Task ProcessClientConnectionAsync(NamedPipeServerStream serverStream)
    {
        using (serverStream)
        {
            try
            {
                // Baca request lebih dulu agar Windows ImpersonateNamedPipeClient dijamin memiliki data masuk (Win32 contract)
                IpcRequestEnvelope? request = null;
                try
                {
                    request = await ReadRequestAsync(serverStream);
                }
                catch
                {
                    request = null;
                }

                if (request == null)
                {
                    var invalidReqResp = new IpcResponseEnvelope(
                        RequestId: Guid.NewGuid().ToString("N"),
                        Accepted: false,
                        OperationId: null,
                        ErrorCode: "INVALID_REQUEST_ENVELOPE",
                        Message: "Invalid IPC request message format.",
                        DetailsJson: null
                    );
                    await WriteResponseAsync(serverStream, invalidReqResp);
                    return;
                }

                var adminIdentifier = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
                var interactiveIdentifier = new SecurityIdentifier(WellKnownSidType.InteractiveSid, null);
                string? hostUserSid = null;
                try { hostUserSid = WindowsIdentity.GetCurrent().User?.Value; } catch { }

                var currentOwner = OwnerSid;
                bool isOwnerBound = !string.IsNullOrEmpty(currentOwner) &&
                                    !currentOwner.Equals("S-1-5-18", StringComparison.OrdinalIgnoreCase);

                bool isAuthorizedConnection = false;
                bool isAdminOrInteractive = false;
                bool isCallerAdmin = false;
                string? clientUserSid = null;

                serverStream.RunAsClient(() =>
                {
                    var current = WindowsIdentity.GetCurrent();
                    if (current.User != null)
                    {
                        clientUserSid = current.User.Value;
                        var principal = new WindowsPrincipal(current);

                        bool isOwner = isOwnerBound && clientUserSid.Equals(currentOwner, StringComparison.OrdinalIgnoreCase);
                        bool isSystem = current.User.IsWellKnown(WellKnownSidType.LocalSystemSid);
                        bool isHostProcessUser = !string.IsNullOrEmpty(hostUserSid) && clientUserSid.Equals(hostUserSid, StringComparison.OrdinalIgnoreCase);
                        isCallerAdmin = principal.IsInRole(WindowsBuiltInRole.Administrator) ||
                                        (current.Groups != null && current.Groups.Contains(adminIdentifier));
                        bool isInteractive = current.Groups != null &&
                                             current.Groups.Contains(interactiveIdentifier);

                        isAdminOrInteractive = isCallerAdmin || isInteractive || isHostProcessUser;

                        if (!isOwnerBound)
                        {
                            if (isAdminOrInteractive || isSystem)
                            {
                                isAuthorizedConnection = true;
                            }
                        }
                        else if (isOwner || isSystem || isCallerAdmin)
                        {
                            isAuthorizedConnection = true;
                        }
                    }
                });

                if (!isAuthorizedConnection)
                {
                    var rejectResponse = new IpcResponseEnvelope(
                        RequestId: request.RequestId,
                        Accepted: false,
                        OperationId: null,
                        ErrorCode: "UNAUTHORIZED_CLIENT_SID",
                        Message: "IPC access denied: caller SID does not match installation Owner SID.",
                        DetailsJson: null
                    );
                    await WriteResponseAsync(serverStream, rejectResponse);
                    return;
                }

                await _enrollmentLock.WaitAsync(_cts.Token);
                try
                {
                    currentOwner = OwnerSid;
                    isOwnerBound = !string.IsNullOrEmpty(currentOwner) &&
                                   !currentOwner.Equals("S-1-5-18", StringComparison.OrdinalIgnoreCase);

                    if (!isOwnerBound)
                    {
                        if (!PreEnrollmentAllowedCommands.Contains(request.Command))
                        {
                            var notEnrolledResp = new IpcResponseEnvelope(
                                RequestId: request.RequestId,
                                Accepted: false,
                                OperationId: null,
                                ErrorCode: "OWNER_NOT_ENROLLED",
                                Message: "Installation does not have an authorized Owner SID yet. Complete owner enrollment before running mutations.",
                                DetailsJson: null
                            );
                            await WriteResponseAsync(serverStream, notEnrolledResp);
                            return;
                        }

                        if (request.Command == IpcCommands.EnrollOwner)
                        {
                            if (!isAdminOrInteractive || string.IsNullOrEmpty(clientUserSid) || clientUserSid.Equals("S-1-5-18", StringComparison.OrdinalIgnoreCase))
                            {
                                var denyEnroll = new IpcResponseEnvelope(
                                    RequestId: request.RequestId,
                                    Accepted: false,
                                    OperationId: null,
                                    ErrorCode: "ENROLLMENT_UNAUTHORIZED",
                                    Message: "Only a local interactive user or Administrator account can bind installation ownership.",
                                    DetailsJson: null
                                );
                                await WriteResponseAsync(serverStream, denyEnroll);
                                return;
                            }

                            var previousOwner = OwnerSid;
                            try
                            {
                                if (OnOwnerEnrolled != null)
                                {
                                    await OnOwnerEnrolled(clientUserSid);
                                }
                                OwnerSid = clientUserSid;
                            }
                            catch (Exception ex)
                            {
                                OwnerSid = previousOwner;
                                var failPersist = new IpcResponseEnvelope(
                                    RequestId: request.RequestId,
                                    Accepted: false,
                                    OperationId: null,
                                    ErrorCode: "ENROLLMENT_PERSISTENCE_FAILED",
                                    Message: $"Failed to persist Owner SID binding: {ex.Message}",
                                    DetailsJson: null
                                );
                                await WriteResponseAsync(serverStream, failPersist);
                                return;
                            }
                        }
                    }
                    else if (request.Command == IpcCommands.EnrollOwner)
                    {
                        if (!string.Equals(clientUserSid, currentOwner, StringComparison.OrdinalIgnoreCase) && !isCallerAdmin)
                        {
                            var conflictResp = new IpcResponseEnvelope(
                                RequestId: request.RequestId,
                                Accepted: false,
                                OperationId: null,
                                ErrorCode: "OWNER_ALREADY_ENROLLED",
                                Message: "This installation is already bound to a different Owner SID.",
                                DetailsJson: null
                            );
                            await WriteResponseAsync(serverStream, conflictResp);
                            return;
                        }
                    }
                }
                finally
                {
                    _enrollmentLock.Release();
                }

                CurrentAuthenticatedClientSid.Value = clientUserSid;
                try
                {
                    var response = await _commandHandler(request);
                    await WriteResponseAsync(serverStream, response);
                }
                finally
                {
                    CurrentAuthenticatedClientSid.Value = null;
                }
            }
            catch
            {
                // Resilient against abrupt client disconnect
            }
            finally
            {
                try { if (serverStream.IsConnected) serverStream.Disconnect(); } catch { }
            }
        }
    }

    private static async Task<IpcRequestEnvelope?> ReadRequestAsync(NamedPipeServerStream stream)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        var line = await reader.ReadLineAsync();
        if (string.IsNullOrWhiteSpace(line)) return null;
        return JsonSerializer.Deserialize<IpcRequestEnvelope>(line);
    }

    private static async Task WriteResponseAsync(NamedPipeServerStream stream, IpcResponseEnvelope response)
    {
        var json = JsonSerializer.Serialize(response);
        var bytes = Encoding.UTF8.GetBytes(json + "\n");
        await stream.WriteAsync(bytes);
        await stream.FlushAsync();
        try { stream.WaitForPipeDrain(); } catch { }
    }
}
