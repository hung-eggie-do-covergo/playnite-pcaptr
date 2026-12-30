using System;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Playnite.SDK;

namespace PCaptr.Playnite
{
    /// <summary>
    /// Harmony prefix on SV's only delete, TryDeleteScreenshot: PCaptr items go to clipd's trash instead
    /// (playnite-plugin.md, Delete in SV). Kept apart so a missing 0Harmony.dll fails at Install, inside the caller's catch.
    /// </summary>
    static class SvDeleteGuard
    {
        static readonly ILogger logger = LogManager.GetLogger();
        static Func<Guid, object, bool> handle;
        static bool patched;

        /// <summary>Throws when this SV version's delete isn't the one we know; the bridge then stays off.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Install(Type dbType, Type shotType, Func<Guid, object, bool> handler)
        {
            var method = dbType.GetMethod("TryDeleteScreenshot", new[] { typeof(Guid), shotType })
                ?? throw new MissingMethodException("TryDeleteScreenshot");
            // Skipping the original leaves the result at default(enum): it must mean Success.
            if (!method.ReturnType.IsEnum || Enum.GetName(method.ReturnType, 0) != "Success")
                throw new MissingMemberException("TryDeleteScreenshot result");
            handle = handler;
            if (patched) return;
            new Harmony("eggie.pcaptr.sv-delete").Patch(method, prefix: new HarmonyMethod(typeof(SvDeleteGuard), nameof(Prefix)));
            patched = true;
        }

        // False skips SV's delete. Parameter names match SV's; object because Screenshot is SV's type.
        static bool Prefix(Guid gameId, object screenshot)
        {
            try { return !handle(gameId, screenshot); }
            catch (Exception e)
            {
                logger.Error(e, "PCaptr: ScreenshotsVisualizer delete skipped");
                return false;
            }
        }
    }
}
