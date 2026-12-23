namespace SoundGuard.Services;

/// <summary>Window/tray actions the view model needs from the application shell.</summary>
public interface IAppShell
{
    void ShowMainWindow();
    void HideMainWindow();
    void ExitApplication();
    void SetTrayTooltip(string text);
    void SetTrayPaused(bool paused);
}
