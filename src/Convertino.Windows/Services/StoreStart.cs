using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;

namespace Convertino.Services;

/// <summary>"Start with Windows" of the Microsoft Store copy: a startup task from the package's manifest, because its Run key would be one only it can see.</summary>
public static class StoreStart
{
    const string Task = "ConvertinoStart"; // the TaskId in packaging/windows/AppxManifest.xml

    /// <summary>The user (Task Manager, Settings) or an administrator switched it off there: a program isn't allowed to switch it on again.</summary>
    public static bool Blocked { get; private set; }

    /// <summary>Windows started us at sign-in, nobody clicked.</summary>
    public static bool AtSignIn()
    {
        if (!Packaged.Real) return false;
        try { return AppInstance.GetActivatedEventArgs()?.Kind == ActivationKind.StartupTask; }
        catch (Exception ex) { Log.Error("startup task", ex); return false; }
    }

    public static async System.Threading.Tasks.Task Apply(bool on)
    {
        if (!Packaged.Real) return;
        try
        {
            var task = await StartupTask.GetAsync(Task);
            var state = task.State;
            if (!on) { if (state == StartupTaskState.Enabled) task.Disable(); state = StartupTaskState.Disabled; }
            else if (state == StartupTaskState.Disabled) state = await task.RequestEnableAsync();
            Blocked = state is StartupTaskState.DisabledByUser or StartupTaskState.DisabledByPolicy;
        }
        catch (Exception ex) { Log.Error("startup task", ex); }
    }
}
