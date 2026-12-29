using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using LilacInstances.Core;

namespace LilacInstances.Control;

/// <summary>Answers control requests. Exits when told to stop or after sitting idle.</summary>
internal static class ControlServer
{
    private static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(15);

    /// <summary>One mouse and one keyboard: a second agent waits until the first one's steps are done.</summary>
    private static readonly object Driver = new();
    private static readonly ManualResetEvent Stopping = new(initialState: false);

    public static void Run(string instanceId, string ownerSid)
    {
        using Mutex single = new(initiallyOwned: false, @"Local\LilacInstances.Control", out bool first);
        if (!first) return;
        PipeSecurity security = CreateSecurity(new SecurityIdentifier(ownerSid));
        List<Task> active = [];
        while (true)
        {
            NamedPipeServerStream pipe = new(
                ControlProtocol.PipeName(instanceId), PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 64 * 1024, 64 * 1024, security);
            IAsyncResult connection = pipe.BeginWaitForConnection(null, null);
            int signal;
            do
            {
                signal = WaitHandle.WaitAny([Stopping, connection.AsyncWaitHandle], IdleLimit);
                active.RemoveAll(task => task.IsCompleted);
            }
            while (signal == WaitHandle.WaitTimeout && active.Count > 0);
            if (signal != 1)
            {
                Task.WaitAll([.. active], TimeSpan.FromSeconds(10)); // Lets a running call release its keys and answer.
                return;
            }
            active.Add(Task.Run(() => Serve(pipe, connection)));
        }
    }

    private static void Serve(NamedPipeServerStream pipe, IAsyncResult connection)
    {
        using (pipe)
        {
            try
            {
                pipe.EndWaitForConnection(connection);
                IReadOnlyList<string[]> steps = ControlProtocol.ReadRequest(pipe);
                bool stop = steps.Any(step => step[0] == ControlProtocol.StopStep);
                if (stop) Stopping.Set();
                ControlResponse response = stop ? new ControlResponse(true, "stopped", []) : Execute(steps, pipe);
                ControlProtocol.WriteResponse(pipe, response);
                pipe.WaitForPipeDrain();
            }
            catch (Exception error) when (error is IOException or InvalidDataException) { } // The caller went away.
        }
    }

    private static ControlResponse Execute(IReadOnlyList<string[]> steps, NamedPipeServerStream pipe)
    {
        lock (Driver)
        {
            return new StepRunner(() =>
                Stopping.WaitOne(0) || !Native.PeekNamedPipe(pipe.SafePipeHandle, IntPtr.Zero, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero)).Run(steps);
        }
    }

    /// <summary>Only the owner and this account, and never over the network.</summary>
    private static PipeSecurity CreateSecurity(SecurityIdentifier owner)
    {
        using WindowsIdentity self = WindowsIdentity.GetCurrent();
        PipeSecurity security = new();
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new PipeAccessRule(self.User, PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(owner, PipeAccessRights.ReadWrite, AccessControlType.Allow));
        return security;
    }
}
