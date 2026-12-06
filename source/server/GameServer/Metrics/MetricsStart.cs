using System;
using System.Reflection;
using DOL.Logging;

namespace DOL.GS.Metrics;

/// <summary>
/// #873: starts the metrics at server start. Metrics are diagnostics and off by default, so a failure (a missing or older
/// OpenTelemetry assembly beside a GameServer.dll built against a newer one) turns them off for this run instead of
/// stopping the whole server. This class uses no OpenTelemetry type, so it loads even when those assemblies don't.
/// </summary>
public static class MetricsStart
{
    public const string On = "on";
    public const string Off = "off";
    public const string Failed = "failed, off for this run";

    private static readonly Logger log = LoggerManager.Create(MethodBase.GetCurrentMethod().DeclaringType);

    /// <param name="enabled">serverconfig.xml's MetricsEnabled</param>
    /// <param name="registerProviders">registers the meter providers (MeterRegistry.RegisterMeterProviders)</param>
    /// <param name="state"><see cref="On"/>, <see cref="Off"/> or <see cref="Failed"/>, for the start-up line</param>
    /// <returns>true: the server keeps starting whether metrics started or not</returns>
    public static bool Start(bool enabled, Action registerProviders, out string state)
    {
        if (!enabled)
        {
            state = Off;
            return true;
        }

        try
        {
            registerProviders();
            state = On;
            return true;
        }
        catch (Exception e)
        {
            if (log.IsErrorEnabled)
                log.Error("Metrics could not start and are off for this run; the server keeps running. " +
                    "Check that runtime/server has the OpenTelemetry assemblies GameServer.dll was built with (#873).", e);

            state = Failed;
            return true;
        }
    }
}
