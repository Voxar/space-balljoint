using VRage.Plugins;
using VRage.Utils;

namespace BalljointPlugin
{
    // Pulsar-loaded plugin. The only reason this class exists is to make
    // Pulsar load the assembly — once loaded, all our types are available
    // for the mod scripts to call via BalljointApi's static methods.
    // No Harmony patches, no game-side hooks; this is a passive code library.
    public class Plugin : IPlugin
    {
        public void Init(object gameInstance)
        {
            MyLog.Default.WriteLine("[Balljoint] Plugin loaded");
        }

        public void Update()
        {
        }

        public void Dispose()
        {
        }
    }
}
