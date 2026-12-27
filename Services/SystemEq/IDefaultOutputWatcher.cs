namespace WolfEQ.Services.SystemEq;

/// <summary>Reports that Windows changed its default playback device.</summary>
public interface IDefaultOutputWatcher : IDisposable
{
    /// <summary>
    /// Raised on any thread, possibly several times per change. Handlers must return at once and
    /// must not call Windows audio APIs from here.
    /// </summary>
    event Action? DefaultOutputChanged;

    /// <summary>Starts listening. Returns false when Windows refuses; safe to call again.</summary>
    bool Start();

    void Stop();
}
