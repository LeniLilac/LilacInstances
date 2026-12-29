using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using LilacInstances.Core;

namespace LilacInstances.Control;

/// <summary>
/// A process can't start another one in a different session without admin rights, but Task Scheduler can start a
/// user's own task wherever that user is signed in. The task only exists while the helper starts.
/// </summary>
internal static class SessionLauncher
{
    private const int LogonInteractiveToken = 3;
    private const int CreateOrUpdate = 6;
    private const int ExecAction = 0;

    public static void Start(string instanceId, string ownerSid)
    {
        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", throwOnError: true));
        service.Connect();
        dynamic folder = service.GetFolder("\\");
        dynamic definition = service.NewTask(0);
        definition.RegistrationInfo.Description = "Lilac Instances agent control (removes itself once started)";
        definition.Principal.LogonType = LogonInteractiveToken;
        definition.Settings.DisallowStartIfOnBatteries = false;
        definition.Settings.StopIfGoingOnBatteries = false;
        definition.Settings.ExecutionTimeLimit = "PT0S";
        definition.Settings.Priority = 5;
        dynamic action = definition.Actions.Create(ExecAction);
        action.Path = Assembly.GetExecutingAssembly().Location;
        action.Arguments = $"serve {instanceId} {ownerSid}";

        string name = "LilacInstances Control " + instanceId;
        dynamic task = folder.RegisterTaskDefinition(name, definition, CreateOrUpdate, null, null, LogonInteractiveToken, null);
        try
        {
            task.Run(null);
            string pipe = ControlProtocol.PipeName(instanceId);
            for (int attempt = 0; attempt < 100; attempt++)
            {
                if (Directory.EnumerateFiles(@"\\.\pipe\").Any(path => path.EndsWith("\\" + pipe, StringComparison.Ordinal))) return;
                Thread.Sleep(100);
            }
            throw new TimeoutException("The control helper did not start inside the instance.");
        }
        finally { folder.DeleteTask(name, 0); }
    }
}
