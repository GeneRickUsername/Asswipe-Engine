using Asswipe.Client.Engine;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Maps;

namespace Asswipe.Client;

public class GameApp : EngineApp
{
    public GameApp(int width, int height, string title = "Asswipe Engine") : base(width, height, title) { }

    protected override void OnStartup()
    {
        if (GameManifest.Active is { EntryMap.Length: > 0 } manifest &&
            MapFiles.ResolvePlayable(manifest.EntryMap) != null)
        {
            var sp = IoCManager.TryResolve<SinglePlayerSystem>();
            if (sp != null && !sp.Play(manifest.EntryMap))
                LogWarning($"[Game] Could not auto-load entry map '{manifest.EntryMap}': {sp.LastError}");
        }
    }
}
